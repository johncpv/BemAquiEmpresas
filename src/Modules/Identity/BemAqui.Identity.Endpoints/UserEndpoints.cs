using BemAqui.BuildingBlocks.Demo;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Identity.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Identity.Endpoints;

public sealed record SetUserGroupsRequest(IReadOnlyList<Guid> GroupIds);

/// <summary>
/// Módulo como o menu vê (FND-06d): a descrição explica, na tela de não liberado, o que o módulo fará. <c>Hidden</c> (ADR 0046): fora
/// de todo perfil do tenant e não liberado; o menu, a busca e a ajuda o escondem, e a rota direta mostra a tela de não liberado.
/// <c>Partial</c> (EXE-RH): não liberado, com parte aberta pelo recurso do perfil (Cargos e Funcionários do RH); o menu mostra só essa parte.
/// <c>SetupPending</c> (PRC-01, ADR 0055 §2): liberado, mas aguardando configuração; o menu, o dock e a busca o escondem e a rota abre.
/// </summary>
public sealed record MyModule(
    string Code, string Name, string Area, int Order, string Description, bool Released, bool Enabled, IReadOnlyList<string> Actions, bool Hidden, bool Partial = false,
    bool SetupPending = false);

/// <summary>
/// Permissões e contexto autenticado do tenant. <c>Profiles</c>: perfis de negócio ativos (ADR 0046), para o menu esconder os
/// recursos por perfil (adendo da PAG-01). <c>AreaLabels</c> (área do dock → rótulo) e <c>Vocabulary</c> (chave → termo) vêm
/// dos perfis de negócio (PERF-03, ADR 0046 §6) e trazem só o que difere do padrão: para a fábrica, os dois vêm vazios.
/// </summary>
public sealed record MyPermissionsResponse(
    IReadOnlyList<string> Permissions, bool IsOwner, string Version, IReadOnlyList<MyModule> Modules, IReadOnlyList<string> Profiles,
    IReadOnlyDictionary<string, string> AreaLabels, IReadOnlyDictionary<string, string> Vocabulary, bool Sandbox = false);

/// <summary>
/// Usuários (FND-06c, módulo <c>identity</c>): ver com <c>identity.view</c>, convidar com <c>identity.create</c> e o
/// resto com <c>identity.edit</c>. Configurações → Segurança no módulo <c>settings</c>. E <c>/me/permissions</c>.
/// </summary>
internal static class UserEndpoints
{
    public static IEndpointRouteBuilder MapUserEndpoints(this IEndpointRouteBuilder api)
    {
        var users = api.MapGroup("/identity/users").WithTags("Usuários e acessos").RequireModule("identity");
        users.MapGet(string.Empty, async (UserService service, CancellationToken ct) => Results.Ok(await service.ListAsync(ct)))
            .RequirePermission("identity.view").WithName("ListUsers").Produces<IReadOnlyList<UserRow>>();
        users.MapPost("/invite", async (InviteUserRequest request, ICurrentUser user, UserService service, CancellationToken ct) =>
                (await service.InviteAsync(request, user.UserId!.Value, ct)).ToHttpResult(invited => Results.Created("/api/v1/identity/users/" + invited.Id, invited)))
            .RequirePermission("identity.create").LockedOnDemoShowcase().WithName("InviteUser").Produces<UserInvited>(201);
        users.MapPost("/{id:guid}/resend-invite", async (Guid id, ICurrentUser user, UserService service, CancellationToken ct) =>
                (await service.ResendInviteAsync(id, user.UserId!.Value, ct)).ToHttpResult())
            .RequirePermission("identity.edit").LockedOnDemoShowcase().WithName("ResendInvite");
        users.MapPost("/{id:guid}/cancel-invite", async (Guid id, ICurrentUser user, UserService service, CancellationToken ct) =>
                (await service.CancelInviteAsync(id, user.UserId!.Value, ct)).ToHttpResult())
            .RequirePermission("identity.edit").LockedOnDemoShowcase().WithName("CancelInvite");
        users.MapPost("/{id:guid}/deactivate", async (Guid id, ICurrentUser user, UserService service, CancellationToken ct) =>
                (await service.DeactivateAsync(id, user.UserId!.Value, ct)).ToHttpResult())
            .RequirePermission("identity.edit").LockedOnDemoShowcase().WithName("DeactivateUser");
        users.MapPost("/{id:guid}/reactivate", async (Guid id, ICurrentUser user, UserService service, CancellationToken ct) =>
                (await service.ReactivateAsync(id, user.UserId!.Value, ct)).ToHttpResult())
            .RequirePermission("identity.edit").LockedOnDemoShowcase().WithName("ReactivateUser");
        users.MapPut("/{id:guid}/groups", async (Guid id, SetUserGroupsRequest request, ICurrentUser user, UserService service, CancellationToken ct) =>
                (await service.SetGroupsAsync(id, request.GroupIds, user.UserId!.Value, ct)).ToHttpResult())
            .RequirePermission("identity.edit").LockedOnDemoShowcase().WithName("SetUserGroups");
        // CFG-03a (S-6): registro profissional copiado para o memorial de cálculo na validação; só quem administra usuários grava.
        users.MapPut("/{id:guid}/professional-register", async (Guid id, SetProfessionalRegisterRequest request, UserService service, CancellationToken ct) =>
                (await service.SetProfessionalRegisterAsync(id, request, ct)).ToHttpResult())
            .RequirePermission("identity.edit").WithName("SetUserProfessionalRegister");

        var security = api.MapGroup("/settings/security").WithTags("Configurações").RequireModule("settings");
        security.MapGet(string.Empty, async (SecuritySettings settings, CancellationToken ct) => Results.Ok(await settings.GetAsync(ct)))
            .RequirePermission("settings.view").WithName("GetSecuritySettings").Produces<SecuritySettingsDto>();
        security.MapPut(string.Empty, async (SecuritySettingsDto request, ICurrentUser user, SecuritySettings settings, CancellationToken ct) =>
                Results.Ok(await settings.SaveAsync(request, user.UserId!.Value, ct)))
            .RequirePermission("settings.edit").WithName("SaveSecuritySettings").LockedOnDemoShowcase().Produces<SecuritySettingsDto>();

        // Permissões de quem está logado (CA 1): o front esconde ações com <Can>; a autorização real é sempre no backend.
        api.MapGet("/me/permissions", async (ICurrentUser user, IPermissionService permissions, TenantContextHolder tenant, IEnumerable<IModuleSetupState> setups, HttpContext http,
                CancellationToken ct) =>
            {
                var effective = await permissions.GetAsync(user.UserId!.Value, ct);
                http.Response.Headers[EffectivePermissions.Header] = effective.Version;
                // PRC-01: o estado do módulo só é lido quando ele está liberado (uma leitura por módulo com porta).
                var pending = new HashSet<string>(StringComparer.Ordinal);
                foreach (var setup in setups.Where(s => tenant.Resolved?.IsReleased(s.ModuleCode) == true))
                {
                    if (!await setup.IsConfiguredAsync(ct))
                    {
                        pending.Add(setup.ModuleCode);
                    }
                }

                var modules = ModuleCatalog.All
                    .OrderBy(m => Array.IndexOf(ModuleAreas.All, m.Area)).ThenBy(m => m.Order)
                    .Select(m =>
                    {
                        var actions = m.Actions.Where(a => effective.Has(m.Code + "." + a)).ToList();
                        return new MyModule(m.Code, m.Name, m.Area, m.Order, m.Description, tenant.Resolved?.IsReleased(m.Code) == true, actions.Count > 0, actions,
                            tenant.Resolved?.IsHidden(m.Code) == true, tenant.Resolved?.IsPartiallyReleased(m.Code) == true, pending.Contains(m.Code));
                    })
                    .ToList();
                var vocabulary = tenant.Resolved?.Vocabulary ?? new Dictionary<string, string>(StringComparer.Ordinal);
                return Results.Ok(new MyPermissionsResponse(effective.Permissions.Order(StringComparer.Ordinal).ToList(), effective.IsOwner, effective.Version, modules,
                    (tenant.Resolved?.Profiles ?? new HashSet<string>()).Order(StringComparer.Ordinal).ToList(),
                    BusinessVocabulary.AreaLabels(vocabulary), vocabulary, tenant.Resolved?.IsSandbox == true)); // INT-12a CA 18: a faixa vem do catálogo
            })
            .WithTags("Identidade").AllowPinSession().WithName("GetMyPermissions").Produces<MyPermissionsResponse>();

        api.MapGet("/me/preferences", async (ICurrentUser user, Preferences preferences, CancellationToken ct) => Results.Ok(await preferences.GetAsync(user.UserId!.Value, ct)))
            .WithTags("Identidade").WithName("GetMyPreferences").Produces<PreferencesDto>();
        api.MapPut("/me/preferences", async (PreferencesDto request, ICurrentUser user, Preferences preferences, CancellationToken ct) =>
                (await preferences.SaveAsync(user.UserId!.Value, request, ct)).ToHttpResult())
            .WithTags("Identidade").WithName("SaveMyPreferences").Produces<PreferencesDto>();

        return api;
    }
}
