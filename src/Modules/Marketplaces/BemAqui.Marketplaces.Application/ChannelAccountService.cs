using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Inventory.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Contracts;
using BemAqui.Marketplaces.Domain;
using BemAqui.Pos.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application;

/// <summary>
/// Contas do canal (MKT-00a CA 13 a 19): lista, detalhe, parâmetros, pausar e retomar. O local de estoque e a loja são conferidos pelos contratos do
/// Estoque e do PDV (um id que não existe, ou de outra empresa, responde o mesmo 422, sem dizer onde está). Conta de outro tenant nem chega aqui: o banco é
/// por tenant, então o id dela é 404 (IDOR). Com o módulo do canal desligado a conta é só leitura (403 <c>module_not_released</c> para editar, pausar e retomar)
/// e a situação gravada não muda.
/// </summary>
public sealed class ChannelAccountService(
    IMarketplacesDb db, ConnectorResolver connectors, ILocations locations, IPosRegisters stores, IEventPublisher events, ICurrentUser currentUser, TimeProvider clock,
    ChannelTokenStore tokens, BemAqui.Platform.Contracts.IMarketplaceDirectory directory, Microsoft.Extensions.Options.IOptions<Authorization.ChannelTokenOptions> tokenOptions,
    Queue.ISyncQueue queue)
{
    public async Task<IReadOnlyList<ChannelAccountSummary>> ListAsync(CancellationToken cancellationToken = default)
    {
        var accounts = await db.ChannelAccounts.AsNoTracking().OrderBy(a => a.Status == ChannelAccountStatus.Disconnected).ThenBy(a => a.Channel).ThenBy(a => a.ConnectedAt)
            .ToListAsync(cancellationToken);
        return accounts.Select(a => new ChannelAccountSummary(
            a.Id, a.Channel, connectors.NameOf(a.Channel), a.DisplayName, a.SellerId, a.Status.ToString(), a.StatusReason, connectors.IsChannelReleased(a.Channel), a.ConnectedAt)).ToList();
    }

    public async Task<Result<ChannelAccountDetail>> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, cancellationToken);
        return account is null ? NotFound() : await ToDetailAsync(account, cancellationToken);
    }

    public async Task<ChannelAccountOptions> OptionsAsync(CancellationToken cancellationToken = default)
    {
        var places = await locations.ActiveAsync(cancellationToken);
        var shops = (await stores.ListStoresAsync(cancellationToken)).Where(s => s.IsActive).OrderBy(s => s.Name).Select(s => new NamedChoice(s.Id, s.Name)).ToList();
        return new ChannelAccountOptions(shops, places.OrderBy(p => p.Name).Select(p => new NamedChoice(p.Id, p.Name)).ToList(), places.FirstOrDefault(p => p.IsDefault)?.Id);
    }

    /// <summary>Edita apelido no ERP, loja e local de estoque (CA 15). Duas gravações sobre a mesma versão: uma aceita e a outra 409 <c>concurrency_conflict</c>.</summary>
    public async Task<Result<ChannelAccountDetail>> UpdateParametersAsync(Guid id, ChannelAccountParametersInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadForChangeAsync(id, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var account = loaded.Value;
        if (input.StockLocationId != account.StockLocationId && (account.PublishStockEnabled || account.IsStockApprovalPending))
        {
            // MKT-00g1 CA 17: com "Enviar estoque" ligada, o local muda só pela prévia ("Aplicar e reenviar"), na rota do estoque publicado.
            return Error.Conflict(Stock.PublishedStockService.PreviewRequiredCode, "Com \"Enviar estoque\" ligada, mude o local de estoque pela prévia e use \"Aplicar e reenviar\".");
        }

        var fields = new Dictionary<string, string[]>();
        if (input.StockLocationId is { } locationId && (await locations.FindAsync([locationId], cancellationToken)).FirstOrDefault(l => l.IsActive) is null)
        {
            fields["stockLocationId"] = ["Escolha um local de estoque ativo."];
        }

        if (input.StoreId is { } storeId && !(await stores.ListStoresAsync(cancellationToken)).Any(s => s.Id == storeId && s.IsActive))
        {
            fields["storeId"] = ["Escolha uma loja ativa."];
        }

        if (fields.Count > 0)
        {
            return Error.Validation(Error.Codes.Validation, "Confira os parâmetros da conta.", fields);
        }

        var changed = account.SetParameters(input.Label, input.StoreId, input.StockLocationId);
        if (changed.IsFailure)
        {
            return changed.Error!;
        }

        db.Entry(account).Property(a => a.Version).OriginalValue = input.Version;
        await db.SaveChangesAsync(cancellationToken);
        return await ToDetailAsync(account, cancellationToken);
    }

    /// <summary>
    /// "Avisos por e-mail" (MKT-00d2 CA 11): liga ou desliga o e-mail de "Vendido sem saldo" e de "Prazo de despacho vencendo". Os dois nascem ligados; a mudança é auditada
    /// (a conta é <c>IAuditable</c>) e segue a mesma regra de versão das outras edições da conta.
    /// </summary>
    public async Task<Result<ChannelAccountDetail>> UpdateEmailNoticesAsync(Guid id, ChannelAccountEmailNoticesInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadForChangeAsync(id, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var account = loaded.Value;
        var changed = account.SetEmailNotices(input.SoldWithoutStock, input.ShippingDeadline);
        if (changed.IsFailure)
        {
            return changed.Error!;
        }

        db.Entry(account).Property(a => a.Version).OriginalValue = input.Version;
        await db.SaveChangesAsync(cancellationToken);
        return await ToDetailAsync(account, cancellationToken);
    }

    /// <summary>
    /// MKT-01d CA 5 e 14: "Origem do estoque" no canal, para a conta com anúncio de estoque por origem e mais de uma origem do vendedor. A forma do valor é conferida
    /// pelo conector do canal (o ERP não conhece o formato); vazio tira a escolha (com mais de uma origem, o estoque desses anúncios para de sair até escolher). Auditado
    /// (a conta é <c>IAuditable</c>) e com a mesma regra de versão das outras edições.
    /// </summary>
    public async Task<Result<ChannelAccountDetail>> UpdateStockOriginAsync(Guid id, ChannelAccountStockOriginInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadForChangeAsync(id, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var account = loaded.Value;
        var value = input.StockOriginId?.Trim();
        if (!connectors.SupportsStockByOrigin(account.Channel))
        {
            return Error.Validation(Error.Codes.Validation, "Este canal não tem estoque por origem.");
        }

        if (!string.IsNullOrEmpty(value)
            && (value.Length > ConnectorSettingKeys.ValueMax || !connectors.IsValidSetting(account.Channel, ConnectorSettingKeys.StockOriginId, value)))
        {
            return Error.Validation(Error.Codes.Validation, "Confira a origem do estoque.",
                new Dictionary<string, string[]> { ["stockOriginId"] = ["Use o número da origem como aparece no " + connectors.NameOf(account.Channel) + "."] });
        }

        var before = ConnectorSettingKeys.Read(account.ConnectorSettings, ConnectorSettingKeys.StockOriginId);
        var changed = account.SetConnectorSetting(ConnectorSettingKeys.StockOriginId, value);
        if (changed.IsFailure)
        {
            return changed.Error!;
        }

        db.Entry(account).Property(a => a.Version).OriginalValue = input.Version;
        await db.SaveChangesAsync(cancellationToken);
        if (!string.IsNullOrEmpty(value) && value != before)
        {
            await ResendOriginRefusalsAsync(account, cancellationToken);
        }

        return await ToDetailAsync(account, cancellationToken);
    }

    /// <summary>Teto de anúncios reenviados de uma vez quando a origem muda (os demais seguem pela conferência ou por "Reenviar estoque").</summary>
    public const int OriginResendMax = 500;

    /// <summary>
    /// Propositivo (CA 5): escolhida a origem, o estoque dos anúncios com estoque por origem que o canal recusou volta para a fila, como o "Reenviar estoque" de cada
    /// um (só com "Enviar estoque" ligada na conta e no vínculo; retido continua retido). Sem isso a recusa só sairia quando o anúncio mudasse no canal.
    /// </summary>
    private async Task ResendOriginRefusalsAsync(ChannelAccount account, CancellationToken cancellationToken)
    {
        if (!account.PublishStockEnabled)
        {
            return;
        }

        var marker = "{\"" + ListingConnectorDataKeys.StockByOrigin + "\":true}";
        var states = await (
            from state in db.PublishedStates
            join link in db.ListingLinks on state.LinkId equals link.Id
            join listing in db.Listings on link.ListingId equals listing.Id
            where link.AccountId == account.Id && link.Status == ListingLinkStatus.Confirmed && link.PublishStock && listing.AccountId == account.Id
                && state.StockStatus == PublishedStockStatus.RejectedByChannel && listing.ConnectorData != null && EF.Functions.JsonContains(listing.ConnectorData, marker)
            select state).Take(OriginResendMax).ToListAsync(cancellationToken);
        if (states.Count == 0)
        {
            return;
        }

        var now = clock.GetUtcNow();
        foreach (var state in states)
        {
            state.Resend();
            db.StockSendLogs.Add(StockSendLog.Of(account.Id, state.LinkId, now, StockSendOutcomes.Resent, StockCauses.Manual, state.StockPublished, state.StockTarget, currentUser.UserId));
        }

        await db.SaveChangesAsync(cancellationToken);
        foreach (var state in states)
        {
            await queue.EnqueueAsync(new Queue.SyncEnqueueRequest(account.Id, Stock.StockSyncKinds.Publish, Stock.StockSyncKinds.KeyOf(state.LinkId), SyncRequestOrigin.Manual,
                new Dictionary<string, string> { [Stock.StockSyncKinds.CauseKey] = StockCauses.Manual, [Stock.StockSyncKinds.VerifyKey] = "1" }), cancellationToken);
        }
    }

    /// <summary>"Pausar" (CA 16): pausa de pessoa. A auditoria guarda quem e quando; o outbox recebe <see cref="ChannelAccountStatusChanged"/> só com ids.</summary>
    public Task<Result<ChannelAccountDetail>> PauseAsync(Guid id, ChannelAccountVersionInput input, CancellationToken cancellationToken = default) =>
        ChangeStatusAsync(id, input, (account, by, at) => account.Pause(by, at), cancellationToken);

    public Task<Result<ChannelAccountDetail>> ResumeAsync(Guid id, ChannelAccountVersionInput input, CancellationToken cancellationToken = default) =>
        ChangeStatusAsync(id, input, (account, _, _) => account.Resume(), cancellationToken);

    private async Task<Result<ChannelAccountDetail>> ChangeStatusAsync(
        Guid id, ChannelAccountVersionInput input, Func<ChannelAccount, Guid, DateTimeOffset, Result> transition, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para pausar ou retomar a conta.");
        }

        var loaded = await LoadForChangeAsync(id, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var account = loaded.Value;
        var result = transition(account, me, clock.GetUtcNow());
        if (result.IsFailure)
        {
            return result.Error!;
        }

        db.Entry(account).Property(a => a.Version).OriginalValue = input.Version;
        events.Publish(new ChannelAccountStatusChanged(account.Id, account.Channel, account.Status.ToString()));
        await db.SaveChangesAsync(cancellationToken);
        return await ToDetailAsync(account, cancellationToken);
    }

    /// <summary>Conta rastreada para mudar: 404 se não existe; 403 <c>module_not_released</c> se o módulo do canal está desligado; 409 se a versão não é a da tela.</summary>
    private async Task<Result<ChannelAccount>> LoadForChangeAsync(Guid id, uint version, CancellationToken cancellationToken)
    {
        var account = await db.ChannelAccounts.FirstOrDefaultAsync(a => a.Id == id, cancellationToken);
        if (account is null)
        {
            return NotFound();
        }

        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (account.Version != version)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "A conta mudou desde que você abriu. Recarregue.");
        }

        return account;
    }

    private async Task<ChannelAccountDetail> ToDetailAsync(ChannelAccount a, CancellationToken cancellationToken)
    {
        string? locationName = null;
        if (a.StockLocationId is { } locationId)
        {
            locationName = await locations.FindAsync([locationId], cancellationToken) is [{ } found, ..] ? found.Name : "Local removido";
        }

        string? storeName = null;
        if (a.StoreId is { } storeId)
        {
            storeName = (await stores.ListStoresAsync(cancellationToken)).FirstOrDefault(s => s.Id == storeId)?.Name ?? "Loja removida";
        }

        // MKT-00b2: o aviso de vencimento (só a data do token, nunca o token) e o aplicativo do canal pausado pela plataforma.
        int? endsInDays = null;
        var now = clock.GetUtcNow();
        if (a.Status is ChannelAccountStatus.Connected or ChannelAccountStatus.Paused && await tokens.RefreshExpiresAtAsync(a.Id, cancellationToken) is { } until
            && until - now <= TimeSpan.FromDays(tokenOptions.Value.ExpiryWarningDays))
        {
            endsInDays = Authorization.ChannelTokenRenewal.DaysLeft(until, now);
        }

        // MKT-01d: o campo "Origem do estoque" só aparece quando a conta tem anúncio com estoque por origem (lido na importação).
        var originSupported = connectors.SupportsStockByOrigin(a.Channel);
        var hasStockByOrigin = originSupported && await db.Listings.AsNoTracking().AnyAsync(l => l.AccountId == a.Id && l.RemovedAt == null && l.ConnectorData != null
            && EF.Functions.JsonContains(l.ConnectorData, "{\"" + ListingConnectorDataKeys.StockByOrigin + "\":true}"), cancellationToken);
        var unavailable = a.Status != ChannelAccountStatus.Disconnected && (await directory.AppAsync(a.Channel, cancellationToken))?.Paused == true;
        return new ChannelAccountDetail(
            a.Id, a.Channel, connectors.NameOf(a.Channel), a.DisplayName, a.SellerId, a.Nickname, a.Label, a.Status.ToString(), a.StatusReason, connectors.IsChannelReleased(a.Channel),
            a.ConnectedAt, a.PausedAt, a.ImportOrdersEnabled, a.PublishStockEnabled, a.PublishPriceEnabled, a.StoreId, storeName, a.StockLocationId, locationName, a.EmailSoldWithoutStock, a.EmailShippingDeadline, a.Version,
            endsInDays, unavailable, a.IsPausedByEnvironment, a.SafetyStockUnits, a.IsStockApprovalPending, a.OtherSystemUpdatesStock, a.PublishStockEnabledAt,
            originSupported, hasStockByOrigin, ConnectorSettingKeys.Read(a.ConnectorSettings, ConnectorSettingKeys.StockOriginId));
    }

    private static Error NotFound() => Error.NotFound(Error.Codes.NotFound, "Conta do canal não encontrada.");
}
