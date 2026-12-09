using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Results;

/// <summary>
/// Conta do canal → Parâmetros: "Imposto estimado sobre a venda (%)" (MKT-00n CA 11, U-5). Ver com <c>marketplaces.view</c> e <c>sales.view_cost</c> (o valor é
/// insumo do resultado); salvar com <c>marketplaces.edit</c> (na rota), de 0 ao teto da plataforma, auditado com antes e depois (a conta é <c>IAuditable</c>). Conta de
/// outra empresa ou inexistente: 404.
/// </summary>
public sealed class ChannelEstimatedTaxService(
    IMarketplacesDb db, IPermissionChecker permissions, IUserDirectory users, ICurrentUser currentUser, ConnectorResolver connectors, IOptions<ChannelResultOptions> options,
    TimeProvider clock)
{
    public async Task<Result<ChannelEstimatedTaxDto>> GetAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return NotFound();
        }

        var canSee = await permissions.HasPermissionAsync("sales", "view_cost", cancellationToken);
        var canEdit = await permissions.HasPermissionAsync("marketplaces", "edit", cancellationToken);
        var by = canSee && account.EstimatedTaxPercentBy is { } userId ? await users.DisplayNameAsync(userId, cancellationToken) : null;
        return new ChannelEstimatedTaxDto(account.Id, canSee || canEdit ? account.EstimatedTaxPercent : null, canSee ? account.EstimatedTaxPercentAt : null, by,
            options.Value.MaxEstimatedTaxPercent, canEdit, account.Version);
    }

    public async Task<Result<ChannelEstimatedTaxDto>> SaveAsync(Guid accountId, ChannelEstimatedTaxInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var account = await db.ChannelAccounts.FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return NotFound();
        }

        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (account.Version != input.Version)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "A conta mudou desde que você abriu. Recarregue.");
        }

        var changed = account.SetEstimatedTaxPercent(input.Percent, options.Value.MaxEstimatedTaxPercent, currentUser.UserId, clock.GetUtcNow());
        if (changed.IsFailure)
        {
            return changed.Error!;
        }

        if (changed.Value)
        {
            db.Entry(account).Property(a => a.Version).OriginalValue = input.Version;
            await db.SaveChangesAsync(cancellationToken);
        }

        return await GetAsync(accountId, cancellationToken);
    }

    private static Error NotFound() => Error.NotFound(Error.Codes.NotFound, "Conta do canal não encontrada.");
}
