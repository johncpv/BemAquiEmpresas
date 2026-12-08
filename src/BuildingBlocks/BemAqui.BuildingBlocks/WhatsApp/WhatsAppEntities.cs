using BemAqui.SharedKernel;

namespace BemAqui.BuildingBlocks.WhatsApp;

/// <summary>
/// Situação da mensagem (ATD-06a CA 1, 5, 7 e 8). <c>Queued</c>: esperando a hora (janela da WPP-01 ou nova tentativa); <c>Held</c>: parada no teto do
/// dia até o dia seguinte; <c>Pending</c>: liberada, aviso <c>whatsapp_message.requested</c> gravado, o Conecta ainda não confirmou; depois só para a
/// frente (<c>Sent</c> → <c>Delivered</c> → <c>Read</c>). <c>Failed</c> e <c>Cancelled</c> são finais.
/// </summary>
public enum WhatsAppStatus
{
    Queued,
    Held,
    Pending,
    Sent,
    Delivered,
    Read,
    Failed,
    Cancelled,
}

/// <summary>Categoria do modelo na Meta: <c>Utility</c> (avisos da WPP-01, exige opt-in) ou <c>Authentication</c> (código pedido pela própria pessoa).</summary>
public enum WhatsAppTemplateCategory
{
    Utility,
    Authentication,
}

/// <summary>Modelo do sistema (o texto aprovado na Meta fica no Conecta, ATD-06b): nome, categoria, idioma e as variáveis que ele aceita.</summary>
public sealed record WhatsAppTemplate(string Name, WhatsAppTemplateCategory Category, IReadOnlyList<string> Variables)
{
    public const string Language = "pt_BR";
}

/// <summary>Modelos do sistema. Os avisos de cobrança e de etapa entram com a WPP-01; hoje só o código de verificação (CA 10).</summary>
public static class WhatsAppTemplates
{
    /// <summary>"Código de verificação" (INT-04 CA 12, ATD-06a CA 10): categoria autenticação, fora do opt-in de avisos.</summary>
    public const string IdentityCode = "identity_code";

    public static readonly IReadOnlyList<WhatsAppTemplate> All =
    [
        new(IdentityCode, WhatsAppTemplateCategory.Authentication, ["first_name", "company_name", "code"]),
    ];

    /// <summary>Variáveis que o código de verificação leva e que saem do log depois do envio (como o token do e-mail, D19).</summary>
    public static readonly IReadOnlySet<string> Secret = new HashSet<string>(StringComparer.Ordinal) { "code" };

    public static WhatsAppTemplate? Find(string name) => All.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal));
}

/// <summary>
/// Mensagem de WhatsApp (<c>shared.whatsapp_logs</c>, ATD-06a CA 1): nasce no ERP, que decide se e quando sai (opt-in, janela, <c>dedup_key</c>); o
/// Conecta só transporta. O telefone nunca vai para log, aviso nem auditoria (na auditoria, só o hash).
/// </summary>
public sealed class WhatsAppLog : Entity, IConcurrencyVersioned
{
    public const int ErrorMaxLength = 300;

    /// <summary>Telefone E.164 (<c>+5511999998888</c>).</summary>
    [PersonalData]
    public required string To { get; init; }

    public required string Template { get; init; }

    /// <summary>JSONB: <c>first_name</c>, <c>company_name</c>, <c>link</c> (e <c>code</c> no código de verificação, apagado depois do envio).</summary>
    [PersonalData]
    public required string Variables { get; set; }

    public string? RelatedType { get; init; }

    public Guid? RelatedId { get; init; }

    /// <summary>Chave de deduplicação do chamador (única): a mesma chave devolve a mesma mensagem.</summary>
    public required string DedupKey { get; init; }

    public WhatsAppStatus Status { get; set; } = WhatsAppStatus.Queued;

    public string? ProviderMessageId { get; set; }

    /// <summary>Falhas informadas pelo Conecta (CA 5): 3 com espera crescente, depois <c>Failed</c>.</summary>
    public int Attempts { get; set; }

    public string? Error { get; set; }

    /// <summary>Quando pode sair (janela da WPP-01 ou espera da nova tentativa); no teto do dia, o início do dia seguinte.</summary>
    public DateTimeOffset ScheduledFor { get; set; }

    /// <summary>Depois disso não sai mais: <c>Failed</c> "O Conecta não confirmou o envio".</summary>
    public DateTimeOffset NotAfter { get; init; }

    /// <summary>Carimbo do opt-in da WPP-01 (portal); nulo só no modelo de autenticação.</summary>
    public DateTimeOffset? OptInAt { get; init; }

    public string? OptInTextVersion { get; init; }

    /// <summary>Conexão do Conecta que recebeu o aviso (na liberação) e o aplicativo dela: só ele lê a mensagem.</summary>
    public Guid? ConnectionId { get; set; }

    public Guid? AppId { get; set; }

    /// <summary>Liberada (aviso gravado): base dos tetos do dia.</summary>
    public DateTimeOffset? ReleasedAt { get; set; }

    /// <summary>Último aviso gravado e quantos (CA 8: reenviado uma vez depois de 15 min sem <c>sent</c>).</summary>
    public DateTimeOffset? LastNoticeAt { get; set; }

    public int Notices { get; set; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? SentAt { get; set; }

    public DateTimeOffset? DeliveredAt { get; set; }

    public DateTimeOffset? ReadAt { get; set; }

    public uint Version { get; set; }

    public bool IsFinal => Status is WhatsAppStatus.Failed or WhatsAppStatus.Cancelled or WhatsAppStatus.Read;

    public void Fail(string error)
    {
        Status = WhatsAppStatus.Failed;
        Error = Truncate(error);
        RedactSecrets();
    }

    public void Cancel(string reason)
    {
        Status = WhatsAppStatus.Cancelled;
        Error = Truncate(reason);
        RedactSecrets();
    }

    /// <summary>O código de verificação não fica guardado depois de sair ou de morrer.</summary>
    public void RedactSecrets() => Variables = WhatsAppVariables.Redact(Variables);

    private static string Truncate(string text) => text.Length <= ErrorMaxLength ? text : text[..ErrorMaxLength];
}

/// <summary>
/// "Pediu para sair pelo WhatsApp" (CA 9), por telefone: o SAIR <c>transactional</c> ou <c>all</c> vindo do Conecta. Vale para todos os contatos com o
/// telefone; o VOLTAR só limpa a marca (<see cref="ResumedAt"/>) e <b>não</b> recria o opt-in, que continua sendo só do próprio contato no portal (WPP-01
/// CA 5): opt-in anterior ao SAIR não vale mais. O texto da mensagem do cliente nunca é guardado.
/// </summary>
public sealed class WhatsAppOptOut : Entity, IConcurrencyVersioned
{
    [PersonalData]
    public required string Phone { get; init; }

    public DateTimeOffset OptedOutAt { get; set; }

    public DateTimeOffset? ResumedAt { get; set; }

    /// <summary>Origem do último SAIR (<see cref="WhatsAppOptOutSources"/>): <c>conecta</c>, <c>erp</c> (marcado no ERP) ou <c>portal</c> (WPP-01).</summary>
    public string Source { get; set; } = WhatsAppOptOutSources.Conecta;

    /// <summary>Origem do último VOLTAR (ATD-06a CA 11); nula enquanto não houve VOLTAR.</summary>
    public string? ResumeSource { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public uint Version { get; set; }

    /// <summary>A marca de saída vale: o último SAIR é mais novo que o último VOLTAR.</summary>
    public bool Active => ResumedAt is null || ResumedAt < OptedOutAt;

    /// <summary>Origem da mudança vigente: a do SAIR, se a marca vale; senão a do VOLTAR.</summary>
    public string? CurrentSource => Active ? Source : ResumeSource;

    /// <summary>Quando a mudança vigente aconteceu.</summary>
    public DateTimeOffset CurrentAt => Active ? OptedOutAt : ResumedAt ?? OptedOutAt;
}

/// <summary>
/// De onde veio a mudança da marca de saída (ATD-06a CA 9 e 11). Só a que nasce no ERP (<see cref="Erp"/> ou <see cref="Portal"/>) gera o aviso
/// <c>whatsapp_opt_out.changed</c> e é lida pelo Conecta: a que veio do Conecta nunca volta para ele (sem laço).
/// </summary>
public static class WhatsAppOptOutSources
{
    public const string Conecta = "conecta";
    public const string Erp = "erp";
    public const string Portal = "portal";

    public static bool FromErp(string? source) => source is Erp or Portal;
}

/// <summary>"Enviar avisos pelo WhatsApp do Conecta" (CA 6): uma linha por tenant, ligada com <c>settings.edit</c> e 2FA de novo. Auditada.</summary>
public sealed class WhatsAppSettings : Entity, IAuditable
{
    public bool Enabled { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public Guid? UpdatedBy { get; set; }
}
