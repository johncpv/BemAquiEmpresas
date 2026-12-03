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
/// tenant resolvido, recusa (falha fechada).
/// </summary>
public sealed class SandboxEmailGuard(ITenantContext tenant, IServiceProvider services) : IEmailSendGuard
{
    /// <summary>Modelos de conta: convite, recuperação de senha e aviso de bloqueio da conta. Lista fechada em código.</summary>
    public static readonly IReadOnlySet<string> AccountTemplates = new HashSet<string>(StringComparer.Ordinal) { "invite", "password-reset", "account-locked" };

    public string Template => IEmailSendGuard.AllTemplates;

    public async Task<string?> SkipReasonAsync(EmailLog log, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(log);
        var resolved = SandboxEffects.Of(tenant);
        if (resolved is { IsSandbox: false })
        {
            return null;
        }

        if (resolved is null || !AccountTemplates.Contains(log.Template) || !string.IsNullOrEmpty(log.Cc) || log.AttachmentIds.Length > 0
            || services.GetService<ISandboxAccountRecipients>() is not { } recipients
            || !await recipients.IsAccountRecipientAsync(log.To, cancellationToken))
        {
            return SandboxErrors.EmailSkippedReason;
        }

        return null;
    }
}
