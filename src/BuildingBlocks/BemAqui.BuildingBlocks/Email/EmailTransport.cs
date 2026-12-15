using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace BemAqui.BuildingBlocks.Email;

/// <summary>Seção <c>Email</c>. SMTP da plataforma; o SES entra pela interface SMTP dele. SMTP por tenant: CAD-06.</summary>
public sealed class EmailOptions
{
    public const string Section = "Email";

    public string FromAddress { get; set; } = "nao-responda@bemaquiapp.com.br";

    public string FromName { get; set; } = "BemAqui Empresas";

    public string SmtpHost { get; set; } = "localhost";

    public int SmtpPort { get; set; } = 587;

    public string? SmtpUsername { get; set; }

    /// <summary>Senha do SMTP (secret; nunca logada).</summary>
    public string? SmtpPassword { get; set; }

    /// <summary>None, StartTls ou SslOnConnect.</summary>
    public string Security { get; set; } = "StartTls";

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
}

public sealed record OutgoingEmail(string To, RenderedEmail Content, string? LogoContentId = null, byte[]? Logo = null, string? LogoContentType = null)
{
    public IReadOnlyList<string> Cc { get; init; } = [];

    public string? ReplyTo { get; init; }

    public string? FromName { get; init; }

    public IReadOnlyList<EmailAttachment> Attachments { get; init; } = [];

    /// <summary>Empresa dona do e-mail (INT-12a CA 10): o transporte dos tenants recusa sem ela (falha fechada).</summary>
    public Guid? TenantId { get; init; }

    /// <summary>Prova da guarda do ambiente de teste (M6): só a <see cref="SandboxEmailGuard"/> emite; o transporte confere o selo, o tenant e o destinatário.</summary>
    public SandboxEmailClearance? SandboxClearance { get; init; }
}

public sealed record EmailAttachment(string FileName, string ContentType, byte[] Content);

/// <summary>Transporte dos e-mails das empresas (fila <c>email</c>): exige o tenant do e-mail.</summary>
public interface IEmailTransport
{
    Task SendAsync(OutgoingEmail email, CancellationToken cancellationToken);
}

/// <summary>Transporte dos alertas de plataforma (INT-12a CA 10, I2): escopo próprio e explícito, sem tenant. Só o alerta da plataforma usa.</summary>
public interface IPlatformEmailTransport
{
    Task SendAsync(OutgoingEmail email, CancellationToken cancellationToken);
}

/// <summary>
/// SMTP dos tenants. Segunda barreira do ambiente de teste (INT-12a CA 10 e 14): sem tenant, tenant desconhecido ou empresa de teste com e-mail não liberado
/// pela guarda, recusa antes de abrir a conexão.
/// </summary>
public sealed class SmtpEmailTransport(IOptions<EmailOptions> options, IServiceProvider services) : IEmailTransport
{
    public async Task SendAsync(OutgoingEmail email, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(email);
        if (email.TenantId is not { } tenantId
            || services.GetService(typeof(Tenancy.ITenantResolver)) is not Tenancy.ITenantResolver resolver
            || await resolver.FindByIdAsync(tenantId, cancellationToken) is not { } tenant
            || (!Sandbox.SandboxEffects.IsLive(tenant) && !(tenant.IsSandbox && email.SandboxClearance?.Covers(email, tenantId) == true)))
        {
            throw new Sandbox.SandboxRefusedException(Sandbox.SandboxEffects.BusinessEmail);
        }

        await SmtpSender.SendAsync(options.Value, email, cancellationToken);
    }
}

/// <summary>SMTP dos alertas de plataforma (sem tenant).</summary>
public sealed class SmtpPlatformEmailTransport(IOptions<EmailOptions> options) : IPlatformEmailTransport
{
    public Task SendAsync(OutgoingEmail email, CancellationToken cancellationToken) => SmtpSender.SendAsync(options.Value, email, cancellationToken);
}

/// <summary>Envio por SMTP (MailKit). O logo vai inline (cid) a partir do armazenamento interno; nenhuma URL é buscada.</summary>
internal static class SmtpSender
{
    public static async Task SendAsync(EmailOptions settings, OutgoingEmail email, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(email);
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(email.FromName ?? settings.FromName, settings.FromAddress));
        message.To.Add(MailboxAddress.Parse(email.To));
        foreach (var cc in email.Cc)
        {
            message.Cc.Add(MailboxAddress.Parse(cc));
        }

        if (email.ReplyTo is { } replyTo)
        {
            message.ReplyTo.Add(MailboxAddress.Parse(replyTo));
        }
        message.Subject = email.Content.Subject;

        var body = new BodyBuilder { HtmlBody = email.Content.Html, TextBody = email.Content.Text };
        if (email.Logo is { Length: > 0 } && email.LogoContentId is not null)
        {
            var logo = body.LinkedResources.Add("logo", email.Logo, ContentType.Parse(email.LogoContentType ?? "image/png"));
            logo.ContentId = email.LogoContentId;
        }

        foreach (var file in email.Attachments)
        {
            body.Attachments.Add(file.FileName, file.Content, ContentType.Parse(file.ContentType));
        }

        message.Body = body.ToMessageBody();

        using var client = new SmtpClient { Timeout = (int)settings.Timeout.TotalMilliseconds };
        var security = Enum.TryParse<SecureSocketOptions>(settings.Security, ignoreCase: true, out var parsed) ? parsed : SecureSocketOptions.StartTls;
        await client.ConnectAsync(settings.SmtpHost, settings.SmtpPort, security, cancellationToken);
        if (!string.IsNullOrEmpty(settings.SmtpUsername))
        {
            await client.AuthenticateAsync(settings.SmtpUsername, settings.SmtpPassword ?? string.Empty, cancellationToken);
        }

        await client.SendAsync(message, cancellationToken);
        await client.DisconnectAsync(quit: true, cancellationToken);
    }
}
