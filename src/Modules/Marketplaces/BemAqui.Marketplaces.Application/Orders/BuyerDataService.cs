using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Privacy;
using BemAqui.Marketplaces.Domain;
using BemAqui.Sales.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>Endereço como o canal informou (fiscal) ou como está no pedido de venda (entrega).</summary>
public sealed record ChannelBuyerAddressView(string? Zip, string? Street, string? Number, string? Complement, string? District, string? City, string? State);

/// <summary>
/// Bloco "Comprador" completo (MKT-00o CA 4): só com <c>marketplaces.view_buyer_data</c>, por rota própria e com a leitura registrada. Eliminado pelo prazo, os
/// campos vêm nulos e <c>PurgedAt</c> diz quando; com nota, nome, documento e endereço fiscal ficam (<c>FiscalKept</c>).
/// </summary>
public sealed record ChannelBuyerFullView(Guid OrderId, string ExternalId, string? Nickname, string? Name, string? Document, ChannelBuyerAddressView? FiscalAddress,
    DateTimeOffset? PurgedAt, bool FiscalKept, DateOnly? PurgeAfter);

/// <summary>
/// Bloco "Entrega" (MKT-00o CA 5, U-3): destinatário e endereço de entrega completos, com o documento do comprador <b>sempre mascarado</b>; sem o endereço fiscal.
/// <c>HasSalesOrder</c> falso: o pedido ainda não virou pedido de venda (não há entrega para corrigir). <c>CanChange</c>: dá para corrigir (antes do envio).
/// </summary>
public sealed record ChannelDeliveryView(Guid OrderId, bool HasSalesOrder, string? Recipient, ChannelBuyerAddressView? Address, string? Notes, string? DocumentMasked,
    bool CanChange, DateTimeOffset? PurgedAt);

/// <summary>Correção do endereço de entrega por uma pessoa (CA 5): valida como o dado de fora (CEP, UF, IBGE, sem HTML, cortado no tamanho).</summary>
public sealed record ChannelDeliveryInput(string? Recipient, string? Zip, string? Street, string? Number, string? Complement, string? District, string? City, string? State,
    string? IbgeCode, string? Notes);

/// <summary>Prazo de eliminação da empresa (CA 6): o valor, a faixa, se já foi gravado e a frase do efeito.</summary>
public sealed record BuyerDataRetentionView(int Days, int MinDays, int MaxDays, int DefaultDays, bool Configured, string Effect, uint Version);

public sealed record BuyerDataRetentionInput(int Days, uint? Version);

/// <summary>
/// Dado do comprador por permissão (MKT-00o CA 4 a 6). Fechado por padrão: a lista e o detalhe do espelho saem mascarados para todos; o completo só por estas rotas.
/// O banco é do tenant: pedido de outra empresa nem chega aqui, e pedido de outra conta ou inexistente responde o mesmo 404. Nada aqui chama o canal.
/// </summary>
public sealed class BuyerDataService(IMarketplacesDb db, IExternallyPaidOrders salesOrders, IAuditWriter audit, ICurrentUser currentUser, TimeProvider clock)
{
    public const string LabelNotAvailableCode = "label_not_available";
    public const string LabelNotAvailableMessage = "A etiqueta vem do canal e ainda não está disponível para este pedido. Imprima a etiqueta no painel do canal.";
    public const string NoSalesOrderCode = "channel_order_without_sales_order";
    public const string ActorLabel = "Canais de venda";

    /// <summary>CA 4: o comprador inteiro, com uma linha <c>SensitiveRead</c> por abertura do bloco (pedido, quem e quando; sem o dado).</summary>
    public async Task<Result<ChannelBuyerFullView>> GetBuyerAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var order = await db.ChannelOrders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, cancellationToken);
        if (order is null)
        {
            return NotFound();
        }

        await audit.RecordReadAsync(nameof(ChannelOrder), order.Id.ToString(), "Dado do comprador do pedido " + order.ExternalId, cancellationToken);
        var fiscal = order.BuyerAddressStreet is null && order.BuyerAddressZip is null && order.BuyerAddressCity is null ? null
            : new ChannelBuyerAddressView(order.BuyerAddressZip, order.BuyerAddressStreet, order.BuyerAddressNumber, order.BuyerAddressComplement, order.BuyerAddressDistrict,
                order.BuyerAddressCity, order.BuyerAddressState);
        return new ChannelBuyerFullView(order.Id, order.ExternalId, order.BuyerNickname, order.BuyerName,
            order.BuyerDocument is null ? null : BrazilianDocuments.Format(order.BuyerDocument), fiscal, order.BuyerDataPurgedAt, order.BuyerDataFiscalKept,
            order.BuyerDataPurgeAfter);
    }

    /// <summary>CA 5: a entrega do pedido, com a leitura registrada; o documento sai mascarado mesmo para quem tem as duas ações.</summary>
    public async Task<Result<ChannelDeliveryView>> GetDeliveryAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var order = await db.ChannelOrders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, cancellationToken);
        if (order is null)
        {
            return NotFound();
        }

        await audit.RecordReadAsync(nameof(ChannelOrder), order.Id.ToString(), "Entrega do pedido " + order.ExternalId, cancellationToken);
        return await DeliveryAsync(order, cancellationToken);
    }

    /// <summary>
    /// CA 5: "Salvar endereço" até o despacho, pelo <see cref="IExternallyPaidOrders.UpdateDeliveryAsync"/> (mesma validação de formato do dado de fora; a linha do
    /// tempo diz quem mudou, sem o endereço; a auditoria grava mascarado). Enviado: 409 do Vendas.
    /// </summary>
    public async Task<Result<ChannelDeliveryView>> UpdateDeliveryAsync(Guid id, ChannelDeliveryInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para corrigir o endereço.");
        }

        var order = await db.ChannelOrders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, cancellationToken);
        if (order is null)
        {
            return NotFound();
        }

        if (order.SalesOrderId is null || await KeyAsync(order, cancellationToken) is not { } key)
        {
            return Error.Conflict(NoSalesOrderCode, "O pedido ainda não virou pedido de venda: não há entrega para corrigir.");
        }

        var shipTo = new ExternallyPaidShipTo(input.Recipient, input.Zip, input.Street, input.Number, input.Complement, input.District, input.City, input.IbgeCode, input.State,
            input.Notes);
        var updated = await salesOrders.UpdateDeliveryAsync(SalesOrderOrigin.Marketplace, key.Key, new ExternallyPaidDeliveryUpdate(key.Channel, order.AccountId, shipTo, ActorUserId: me),
            ActorLabel, cancellationToken);
        if (updated.IsFailure)
        {
            return updated.Error!;
        }

        // Revisão B2: a resposta devolve a entrega inteira; a leitura fica registrada como no GET.
        await audit.RecordReadAsync(nameof(ChannelOrder), order.Id.ToString(), "Entrega do pedido " + order.ExternalId, cancellationToken);
        return await DeliveryAsync(order, cancellationToken);
    }

    /// <summary>CA 5: "Imprimir etiqueta" exige a ação na rota; a busca da etiqueta no canal é da MKT-01g, então responde 409 com o caminho no painel do canal.</summary>
    public async Task<Result<bool>> LabelAsync(Guid id, CancellationToken cancellationToken = default) =>
        await db.ChannelOrders.AsNoTracking().AnyAsync(o => o.Id == id, cancellationToken)
            ? Error.Conflict(LabelNotAvailableCode, LabelNotAvailableMessage)
            : NotFound();

    public async Task<BuyerDataRetentionView> GetRetentionAsync(CancellationToken cancellationToken = default) =>
        ToView(await db.ChannelOrderSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken) ?? ChannelOrderSettings.Default());

    /// <summary>CA 6: um prazo por empresa, de 30 a 365 dias, auditado com antes e depois (a linha de parâmetros é <c>IAuditable</c>).</summary>
    public async Task<Result<BuyerDataRetentionView>> SaveRetentionAsync(BuyerDataRetentionInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para mudar o prazo.");
        }

        var settings = await db.ChannelOrderSettings.FirstOrDefaultAsync(cancellationToken);
        var created = settings is null;
        settings ??= ChannelOrderSettings.Default();
        if (!created && input.Version is { } version && settings.Version != version)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "O prazo mudou desde que você abriu. Recarregue.");
        }

        var set = settings.SetBuyerDataRetention(input.Days, me, clock.GetUtcNow());
        if (set.IsFailure)
        {
            return set.Error!;
        }

        if (created)
        {
            db.ChannelOrderSettings.Add(settings);
        }
        else if (input.Version is { } original)
        {
            db.Entry(settings).Property(s => s.Version).OriginalValue = original;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException) when (created)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "O prazo mudou desde que você abriu. Recarregue.");
        }

        return ToView(settings);
    }

    /// <summary>A frase do efeito, com o prazo (CA 6).</summary>
    public static string EffectOf(int days) =>
        $"Pedidos cancelados sem nota perdem os dados do comprador {days} dias depois. Pedidos entregues também; com nota, sai só o endereço de entrega.";

    private static BuyerDataRetentionView ToView(ChannelOrderSettings settings) =>
        new(settings.BuyerDataRetentionDays, BuyerDataRetention.MinDays, BuyerDataRetention.MaxDays, BuyerDataRetention.DefaultDays, settings.BuyerDataRetentionSetAt is not null,
            EffectOf(settings.BuyerDataRetentionDays), settings.Version);

    private async Task<ChannelDeliveryView> DeliveryAsync(ChannelOrder order, CancellationToken cancellationToken)
    {
        var document = BuyerDataMask.Document(order.BuyerDocument);
        if (order.SalesOrderId is null || await KeyAsync(order, cancellationToken) is not { } key)
        {
            return new ChannelDeliveryView(order.Id, false, null, null, null, document, false, order.BuyerDataPurgedAt);
        }

        var delivery = await salesOrders.GetDeliveryAsync(SalesOrderOrigin.Marketplace, key.Key, key.Channel, order.AccountId, cancellationToken);
        if (delivery.IsFailure)
        {
            return new ChannelDeliveryView(order.Id, false, null, null, null, document, false, order.BuyerDataPurgedAt);
        }

        var d = delivery.Value;
        var address = d.ShipTo is { } s ? new ChannelBuyerAddressView(s.Zip, s.Street, s.Number, s.Complement, s.District, s.City, s.State) : null;
        return new ChannelDeliveryView(order.Id, true, d.ShipTo?.Name, address, d.ShipTo?.Notes, document, d.CanChange, order.BuyerDataPurgedAt);
    }

    private async Task<(string Key, string Channel)?> KeyAsync(ChannelOrder order, CancellationToken cancellationToken)
    {
        var account = await db.ChannelAccounts.AsNoTracking().Where(a => a.Id == order.AccountId).Select(a => new { a.Channel, a.SellerId }).FirstOrDefaultAsync(cancellationToken);
        return account is null ? null : (ChannelOrderKey.Build(account.Channel, account.SellerId, order.ExternalId), account.Channel);
    }

    private static Error NotFound() => Error.NotFound(Error.Codes.NotFound, "Pedido do canal não encontrado.");
}
