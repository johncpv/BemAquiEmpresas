using System.Text.Json;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Platform.Application.Auth;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace BemAqui.Platform.Application.PartnerApps;

/// <summary>
/// O que os três serviços da Plataforma → Aplicativos parceiros compartilham (INT-11): a leitura sem rastreio, a trava da linha, o 2FA de novo, a auditoria
/// explícita do catálogo e a recarga da foto com limite. A ordem de toda ação sensível é fixa (CA 14, T13): pré-condições só de leitura →
/// <see cref="StepUpAsync"/> fora de transação → transação da mudança com a auditoria.
/// </summary>
public sealed class PartnerAppSupport(IPartnerAppsDb db, PlatformAuthService auth, IPartnerAppCatalog catalog, IAppDefinitions apps, IConfiguration configuration, TimeProvider clock)
{
    /// <summary>Chave fixa da trava consultiva do cadastro (unicidade do nome dentro da transação, CA 6).</summary>
    public const long RegistryLock = 0x5041_5254_4E45_5231; // "PARTNER1"

    public static readonly TimeSpan RefreshLimit = TimeSpan.FromSeconds(5);

    public static Error NotFound { get; } = Error.NotFound(Error.Codes.NotFound, "Aplicativo parceiro não encontrado.");

    public static Error Changed { get; } = Error.Conflict("partner_app_changed", "O aplicativo foi alterado por outra pessoa. Recarregue e tente de novo.");

    public IPartnerAppsDb Db => db;

    public DateTimeOffset Now => clock.GetUtcNow();

    /// <summary>O aplicativo sem rastreio (pré-condição): nenhuma entidade do aplicativo fica no contexto antes do 2FA.</summary>
    public Task<PartnerApp?> ReadAsync(string clientId, CancellationToken cancellationToken) =>
        db.PartnerApps.AsNoTracking().FirstOrDefaultAsync(a => a.ClientId == clientId, cancellationToken);

    /// <summary>
    /// 2FA de novo (CA 14) fora de transação: o <see cref="PlatformAuthService.VerifyStepUpAsync"/> grava no mesmo contexto (auditoria, contador de falhas, passo
    /// usado). Por isso o contexto não pode ter mudança do aplicativo pendente; a guarda confere e falha alto se tiver.
    /// </summary>
    public async Task<Error?> StepUpAsync(Guid adminId, string? totpCode, string action, string? ip, CancellationToken cancellationToken)
    {
        if (db.ChangeTracker.HasChanges() || db.Database.CurrentTransaction is not null)
        {
            throw new InvalidOperationException("2FA de novo com mudança pendente ou transação aberta (INT-11 CA 14).");
        }

        var result = await auth.VerifyStepUpAsync(adminId, totpCode, action, ip, cancellationToken);
        db.ChangeTracker.Clear();
        return result.IsFailure ? result.Error : null;
    }

    /// <summary>Trava a linha do aplicativo até o fim da transação (<c>SELECT … FOR UPDATE</c>) e devolve a linha rastreada, relida depois da trava.</summary>
    public async Task<PartnerApp?> LockAsync(Guid appId, CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM catalog.partner_apps WHERE id = {appId} FOR UPDATE", cancellationToken);
        return await db.PartnerApps.FirstOrDefaultAsync(a => a.Id == appId, cancellationToken);
    }

    public Task LockRegistryAsync(CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({RegistryLock})", cancellationToken);

    /// <summary>Auditoria do catálogo (CA 23): <c>Entity = PartnerApp</c>, <c>EntityId</c> = o id do aplicativo, o <c>clientId</c> nos detalhes. Nunca segredo, hash, código ou bytes.</summary>
    public void Audit(PartnerApp app, string action, Guid adminId, string? ip, object details)
    {
        ArgumentNullException.ThrowIfNull(app);
        db.AuditEntries.Add(new AuditEntry
        {
            Entity = "PartnerApp",
            EntityId = app.Id.ToString(),
            Action = action,
            UserId = adminId,
            At = clock.GetUtcNow(),
            Ip = ip,
            Origin = "Plataforma",
            Changes = JsonSerializer.Serialize(details),
        });
    }

    /// <summary>Contexto da validação: o <c>client_id</c> do Conecta, o host da plataforma e todo host de empresa (o ERP nunca manda aviso para si mesmo).</summary>
    public async Task<PartnerAppValidationContext> ValidationContextAsync(CancellationToken cancellationToken)
    {
        var hosts = await db.TenantDomains.AsNoTracking().Select(d => d.Host).ToListAsync(cancellationToken);
        var platform = configuration["Platform:Host"];
        hosts.Add(string.IsNullOrWhiteSpace(platform) ? PartnerAppRules.DefaultPlatformHost : platform.Trim());
        return new PartnerAppValidationContext(apps.Conecta.ClientId, hosts);
    }

    /// <summary>
    /// Recarrega a foto deste processo depois do commit (CA 13 e 19), com limite de 5 s, e devolve se ela já mostra o que <paramref name="applied"/> confere. O
    /// <c>RefreshAsync</c> não lança na falha do catálogo, então só a foto prova; esgotado o tempo, falso.
    /// </summary>
    public async Task<bool> RefreshAsync(Func<IReadOnlyList<AppDefinition>, bool> applied, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(RefreshLimit);
        try
        {
            await catalog.RefreshAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        return applied(catalog.Current);
    }

    public async Task<string?> AdminEmailAsync(Guid? adminId, CancellationToken cancellationToken) =>
        adminId is { } id ? await db.PlatformAdmins.AsNoTracking().Where(a => a.Id == id).Select(a => a.Email).FirstOrDefaultAsync(cancellationToken) : null;

    public static Error? ReasonProblem(string? reason, bool required, string field = "reason")
    {
        var text = reason?.Trim() ?? string.Empty;
        if (required && text.Length == 0)
        {
            return Error.Validation(Error.Codes.Validation, "Escreva o motivo.", new Dictionary<string, string[]> { [field] = ["Escreva o motivo."] });
        }

        return text.Length > PartnerAppLifecycle.MaxReasonLength
            ? Error.Validation(Error.Codes.Validation, "Use até 300 caracteres.", new Dictionary<string, string[]> { [field] = ["Use até 300 caracteres."] })
            : null;
    }

    public static string? CleanReason(string? reason) => string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
}
