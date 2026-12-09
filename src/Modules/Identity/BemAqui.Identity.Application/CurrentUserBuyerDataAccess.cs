using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Privacy;
using BemAqui.BuildingBlocks.Tenancy;

namespace BemAqui.Identity.Application;

/// <summary>
/// MKT-00o (revisão A2 e B1): a ação <c>marketplaces.view_buyer_data</c> na permissão efetiva, ou o Proprietário com o módulo de canais desligado na versão do
/// tenant (a ação some da efetiva junto com o módulo). Aplicativo conectado nunca é Proprietário (INT-01 CA 16).
/// </summary>
public sealed class CurrentUserBuyerDataAccess(ICurrentUser user, IPermissionService permissions, TenantContextHolder tenant) : IBuyerDataAccess
{
    private bool? _sees;

    public bool HasCaller => user.UserId is not null;

    public async ValueTask<bool> SeesAsync(CancellationToken cancellationToken = default)
    {
        if (_sees is { } known)
        {
            return known;
        }

        if (user.UserId is not { } id)
        {
            return false;
        }

        var effective = await permissions.GetAsync(id, cancellationToken);
        _sees = effective.Has(BuyerDataMask.Permission)
            || (effective.IsOwner && user.ConnectionId is null && tenant.Resolved is { } resolved && !resolved.IsReleased(BuyerDataMask.Module));
        return _sees.Value;
    }
}
