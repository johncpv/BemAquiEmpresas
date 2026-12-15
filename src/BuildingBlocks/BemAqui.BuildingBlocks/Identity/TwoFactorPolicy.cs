using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace BemAqui.BuildingBlocks.Identity;

/// <summary>
/// Ponto único da exigência de 2FA por tenant (ADR 0063 §4; DEMO-02 CA 15, DEMO-01 CA 6): responde se as regras do login valem e se uma ação pede o código.
/// Lê só o tenant resolvido do catálogo. Falha fechada: sem tenant resolvido, ou com qualquer tipo que não seja demonstração, as regras de hoje valem.
/// </summary>
/// <remarks>
/// Nesta entrega só a demonstração desliga (sempre em <c>Off</c>, por <c>CHECK</c>, sem exceção: nem a lista curta da D3). O modo <c>Off</c> em empresa real, com a lista
/// que nunca desliga, entra na DEMO-01; até lá ele não tem efeito.
/// </remarks>
public static class TwoFactorPolicy
{
    /// <summary>O tenant do escopo tem o 2FA desligado em todas as regras (login e por ação)?</summary>
    public static bool IsOff(ResolvedTenant? tenant) => tenant is { IsDemo: true, TwoFactorMode: TwoFactorMode.Off };

    public static bool IsOff(ITenantContext? tenant) => IsOff((tenant as TenantContextHolder)?.Resolved);

    /// <summary>As regras do login (tenant, grupo, aprovador e Proprietário) valem? Quem já tem 2FA ativo continua usando: isto só decide a obrigatoriedade.</summary>
    public static bool LoginRulesApply(ITenantContext? tenant) => !IsOff(tenant);

    /// <summary>A ação sensível pede o código ("2FA de novo")?</summary>
    public static bool StepUpApplies(ITenantContext? tenant) => !IsOff(tenant);
}

/// <summary>
/// "2FA de novo" pela política (DEMO-02 CA 15): com o 2FA desligado no tenant, a ação segue sem código (e a tela não pede, porque <see cref="IsEnrolledAsync"/>
/// responde verdadeiro e a verificação aceita); senão, o serviço do Identity decide, como sempre. A sessão de PIN (caixa, chão de fábrica) continua recusada,
/// como no filtro <c>IsSatisfied</c> (revisão de segurança do #483, B5).
/// </summary>
public sealed class PolicyStepUpTwoFactor(IStepUpTwoFactor inner, ITenantContext? tenant, IHttpContextAccessor? http = null) : IStepUpTwoFactor
{
    public Task<bool> VerifyAsync(Guid userId, string? code, CancellationToken cancellationToken = default) =>
        TwoFactorPolicy.StepUpApplies(tenant) ? inner.VerifyAsync(userId, code, cancellationToken) : Task.FromResult(!IsPinSession);

    public Task<bool> IsEnrolledAsync(Guid userId, CancellationToken cancellationToken = default) =>
        TwoFactorPolicy.StepUpApplies(tenant) ? inner.IsEnrolledAsync(userId, cancellationToken) : Task.FromResult(!IsPinSession);

    private bool IsPinSession => http?.HttpContext?.User.FindAll(Security.AuthMethods.Claim).Any(c => c.Value == Security.AuthMethods.Pin) == true;
}
