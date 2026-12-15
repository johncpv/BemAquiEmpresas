namespace BemAqui.Platform.Application.Provisioning;

public sealed record ProvisioningStepResult(string Step, string Status, TimeSpan Duration, string? Message);

public sealed record ProvisioningResult(bool Success, Guid? TenantId, IReadOnlyList<ProvisioningStepResult> Steps, string? Error, string? NextStep);

public static class ProvisioningSteps
{
    public const string Register = "Register";

    /// <summary>Perfil de negócio (PERF-02): aplicado no registro, logo depois do plano; a etapa só roda sozinha na retomada.</summary>
    public const string Profile = "Profile";
    public const string CreateRole = "CreateRole";
    public const string CreateDatabase = "CreateDatabase";
    public const string Migrate = "Migrate";
    public const string Seed = "Seed";

    /// <summary>
    /// Padrões só de tenant novo (FIN-10a, <see cref="BemAqui.BuildingBlocks.Tenancy.ITenantProvisioningDefaults"/>): roda com o tenant em
    /// Provisioning; na retomada de um tenant já ativo (inclusive os provisionados antes deste passo existir), é pulado sem gravar.
    /// </summary>
    public const string NewTenantDefaults = "NewTenantDefaults";
    public const string CreateOwner = "CreateOwner";
    public const string SendInvite = "SendInvite";
    public const string Activate = "Activate";

    /// <summary>Pacote de exemplo da empresa de teste (INT-12a CA 8): só existe no provisionamento de empresa de teste.</summary>
    public const string SandboxSeed = "SandboxSeed";

    public static readonly string[] Ordered = [Register, Profile, CreateRole, CreateDatabase, Migrate, Seed, NewTenantDefaults, SandboxSeed, CreateOwner, SendInvite, Activate];

    /// <summary>As etapas do tipo de empresa: a empresa real não tem a <see cref="SandboxSeed"/> (nada muda no provisionamento dela).</summary>
    public static IReadOnlyList<string> For(bool sandbox) => sandbox ? Ordered : [.. Ordered.Where(s => s != SandboxSeed)];

    /// <summary>
    /// As etapas pelo tipo (DEMO-02): a demonstração não tem pacote de exemplo nem convite (os usuários nascem com a senha pelo roteiro de dados, decisão do PO
    /// de 15/12/2026).
    /// </summary>
    public static IReadOnlyList<string> For(BemAqui.SharedKernel.TenantKind kind) => kind switch
    {
        BemAqui.SharedKernel.TenantKind.Sandbox => Ordered,
        BemAqui.SharedKernel.TenantKind.Demo => [.. Ordered.Where(s => s is not (SandboxSeed or CreateOwner or SendInvite))],
        _ => For(sandbox: false),
    };
}
