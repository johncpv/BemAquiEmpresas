using System.Security.Cryptography;
using System.Text;
using BemAqui.Platform.Domain;

namespace BemAqui.Platform.Application.PartnerApps;

/// <summary>Uma mudança de situação permitida (INT-11 CA 10): o que ela exige e como a auditoria e o 2FA a chamam.</summary>
public sealed record PartnerAppTransition(PartnerAppStatus From, PartnerAppStatus To, string Verb, bool RequiresStepUp, bool RequiresReason, string? StepUpAction);

/// <summary>
/// Regras puras do ciclo do aplicativo parceiro (INT-11 CA 10, 12, 13 e 16; ADR 0058 §2 com o adendo da INT-11): mudanças de situação, o que cada ação de
/// credencial e de liberação aceita, o próximo passo e os nomes das ações de 2FA. Conferidas no servidor; a tela só antecipa.
/// </summary>
public static class PartnerAppLifecycle
{
    public const string ActionUpdate = "partner_app.update";
    public const string ActionLogo = "partner_app.logo";
    public const string ActionToDraft = "partner_app.to_draft";
    public const string ActionHomologate = "partner_app.homologate";
    public const string ActionSuspend = "partner_app.suspend";
    public const string ActionReactivate = "partner_app.reactivate";
    public const string ActionGenerate = "partner_app.credential.generate";
    public const string ActionRotate = "partner_app.credential.rotate";
    public const string ActionRevoke = "partner_app.credential.revoke";
    public const string ActionRelease = "partner_app.release";
    public const string ActionWithdraw = "partner_app.withdraw";

    public const int MaxReasonLength = 300;

    /// <summary>As mudanças permitidas, a tabela do CA 10. Qualquer outra responde 409 <c>partner_app_invalid_transition</c>.</summary>
    public static readonly IReadOnlyList<PartnerAppTransition> Transitions =
    [
        new(PartnerAppStatus.Draft, PartnerAppStatus.Testing, "Liberar para teste", false, false, null),
        new(PartnerAppStatus.Testing, PartnerAppStatus.Certifying, "Enviar para homologação", false, false, null),
        new(PartnerAppStatus.Certifying, PartnerAppStatus.Homologated, "Promover a Homologado", true, true, ActionHomologate),
        new(PartnerAppStatus.Certifying, PartnerAppStatus.Testing, "Voltar para teste", false, true, null),
        new(PartnerAppStatus.Testing, PartnerAppStatus.Draft, "Voltar para rascunho", true, true, ActionToDraft),
        new(PartnerAppStatus.Certifying, PartnerAppStatus.Draft, "Voltar para rascunho", true, true, ActionToDraft),
        new(PartnerAppStatus.Homologated, PartnerAppStatus.Suspended, "Suspender", true, true, ActionSuspend),
        new(PartnerAppStatus.Suspended, PartnerAppStatus.Homologated, "Reativar", true, true, ActionReactivate),
    ];

    public static PartnerAppTransition? CanMove(PartnerAppStatus from, PartnerAppStatus to) => Transitions.FirstOrDefault(t => t.From == from && t.To == to);

    /// <summary>
    /// Quem pode ser liberado para uma empresa (CA 16): empresa real só com aplicativo Homologado; empresa de teste (INT-12) também Em teste e Em homologação.
    /// <paramref name="testTenant"/> vem de <c>Tenant.IsSandbox</c> (INT-12a CA 25).
    /// </summary>
    public static bool CanRelease(PartnerAppStatus status, bool testTenant) =>
        status == PartnerAppStatus.Homologated || (testTenant && status is PartnerAppStatus.Testing or PartnerAppStatus.Certifying);

    /// <summary>"Gerar" (CA 12): teste em Em teste, Em homologação e Homologado; produção só em Homologado.</summary>
    public static bool CanGenerate(PartnerAppStatus status, PartnerAppEnvironment environment) => environment == PartnerAppEnvironment.Production
        ? status == PartnerAppStatus.Homologated
        : status is PartnerAppStatus.Testing or PartnerAppStatus.Certifying or PartnerAppStatus.Homologated;

    /// <summary>"Trocar" (CA 13): em Em teste, Em homologação, Homologado e Suspenso (a troca na suspensão é o caminho depois de um vazamento).</summary>
    public static bool CanRotate(PartnerAppStatus status) =>
        status is PartnerAppStatus.Testing or PartnerAppStatus.Certifying or PartnerAppStatus.Homologated or PartnerAppStatus.Suspended;

    /// <summary>O próximo passo do cartão Situação (CA 10 e Propositivo): uma mudança, ou null.</summary>
    public static PartnerAppStatus? NextStep(PartnerAppStatus status) => status switch
    {
        PartnerAppStatus.Draft => PartnerAppStatus.Testing,
        PartnerAppStatus.Testing => PartnerAppStatus.Certifying,
        PartnerAppStatus.Certifying => PartnerAppStatus.Homologated,
        PartnerAppStatus.Suspended => PartnerAppStatus.Homologated,
        _ => null,
    };
}

/// <summary>
/// Segredo do aplicativo parceiro (INT-11 CA 12, T7): 32 bytes de <see cref="RandomNumberGenerator"/> (256 bits) em base64url, com o prefixo do ambiente. No
/// banco só o SHA-256 em hexadecimal minúsculo, o formato que o <c>/oauth/token</c> confere.
/// </summary>
public static class PartnerAppSecretFormat
{
    public const string TestPrefix = BemAqui.BuildingBlocks.Integration.PartnerAppRules.TestSecretPrefix;
    public const string LivePrefix = BemAqui.BuildingBlocks.Integration.PartnerAppRules.LiveSecretPrefix;

    public static string Prefix(PartnerAppEnvironment environment) => environment == PartnerAppEnvironment.Production ? LivePrefix : TestPrefix;

    public static string New(PartnerAppEnvironment environment) =>
        Prefix(environment) + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Hash(string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
    }

    /// <summary>Identificador do segredo na tela: os 4 últimos caracteres do id da linha, nunca um pedaço do segredo ou do hash.</summary>
    public static string Label(Guid id) => id.ToString("N")[^4..];
}
