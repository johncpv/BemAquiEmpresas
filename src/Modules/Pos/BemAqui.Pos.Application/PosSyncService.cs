using BemAqui.BuildingBlocks.Security;
using BemAqui.Identity.Contracts;
using BemAqui.Pos.Contracts;
using BemAqui.Pos.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Pos.Application;

/// <summary>
/// O que o aparelho recebe no aperto de mão (PDV-01 CA 10): tudo vem do principal do aparelho e do banco, nunca do corpo. <c>SalePrefix</c> é o
/// prefixo da época (<c>LOJA-02.3-</c>), que o aparelho completa com a sequência a partir de 1.
/// </summary>
public sealed record PosHandshake(
    Guid DeviceId,
    Guid StoreId,
    string StoreCode,
    string StoreName,
    Guid RegisterId,
    int RegisterNumber,
    int Epoch,
    RegisterUiMode UiMode,
    string SalePrefix,
    DateTimeOffset ServerTime,
    PosReopenedCashSession? ReopenedCashSession = null,
    PosOpenCashSession? OpenCashSession = null);

/// <summary>
/// PDV-18 (ADR 0065): o turno que o servidor tem em aberto (ou em contagem) neste caixa: quem abriu, desde quando e em qual época do aparelho. O
/// aparelho que não conhece esse turno (foi aberto por um aparelho anterior) não abre outro por cima: mostra quem abriu e oferece "Encerrar turno com
/// o supervisor". Nunca traz valores.
/// </summary>
public sealed record PosOpenCashSession(Guid Id, Guid OperatorId, string OperatorName, DateTimeOffset OpenedAt, int DeviceEpoch);

/// <summary>
/// CX-02 CA 10: a sessão do caixa reaberta na retaguarda. O aparelho que não tem sessão aberta retoma esta (sem esperado: só o fundo, o operador
/// e quantas vezes foi reaberta, para não retomar de novo a mesma reabertura).
/// </summary>
public sealed record PosReopenedCashSession(Guid Id, Guid OperatorId, DateTimeOffset OpenedAt, long OpeningCents, int ReopenCount);

/// <summary>Aperto de mão e o segredo novo (só para o cookie).</summary>
public sealed record PosHandshakeResult(PosHandshake Handshake, DeviceSecretRotation Rotation);

/// <summary>
/// Sincronização do aparelho de caixa (PDV-01 CA 8 a 10, ADR 0048). Nesta story, só o aperto de mão: confirma o caixa do aparelho e gira o segredo.
/// A subida de eventos (que aceita o aparelho revogado) e a descida do catálogo são da OFF-01 e da OFF-02.
/// </summary>
public sealed class PosSyncService(IPosDb db, IRegisterDevices devices, BemAqui.BuildingBlocks.Identity.IUserDirectory users, TimeProvider clock)
{
    public const string ReplacedMessage = "Este caixa recebeu outro aparelho. Registre este aparelho de novo.";

    /// <summary>
    /// A loja e o caixa do aparelho, só pelo principal (CA 10; OFF-01 CA 12): o caixa precisa ainda ter este aparelho como o ativo da mesma época, e
    /// os dois precisam estar ativos. Serve ao aperto de mão e à descida do catálogo.
    /// </summary>
    public async Task<Result<(Store Store, Register Register)>> ResolveAsync(DeviceIdentity device, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (device.RegisterId is not { } registerId || device.StoreId is not { } storeId)
        {
            return Error.Forbidden("device_kind", "Este aparelho não é um caixa.");
        }

        var register = await db.Registers.AsNoTracking().FirstOrDefaultAsync(r => r.Id == registerId && r.StoreId == storeId, cancellationToken);
        var store = await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == storeId, cancellationToken);
        if (register is null || store is null || register.ActiveDeviceId != device.DeviceId || register.DeviceEpoch != device.Epoch)
        {
            return Error.Forbidden("device_replaced", ReplacedMessage);
        }

        if (!register.IsActive || !store.IsActive)
        {
            return Error.Forbidden("register_inactive", "Este caixa está desativado. Fale com o gerente da loja.");
        }

        return (store, register);
    }

    public async Task<Result<PosHandshakeResult>> HandshakeAsync(DeviceIdentity device, CancellationToken cancellationToken = default)
    {
        var place = await ResolveAsync(device, cancellationToken);
        if (place.IsFailure)
        {
            return place.Error!;
        }

        var (store, register) = place.Value;

        var sync = await devices.CompleteSyncAsync(device.DeviceId, device.UsedPreviousSecret, cancellationToken);
        if (sync.Status == DeviceSyncStatus.Conflict)
        {
            // B1: outra sincronização deste aparelho girou o segredo primeiro; o aparelho tenta de novo com o segredo que recebeu.
            return Error.Conflict("device_sync_conflict", "Outra sincronização deste aparelho estava em andamento. Tente de novo.");
        }

        if (sync.Rotation is not { } rotation)
        {
            return Error.Forbidden("device_revoked", "Este aparelho foi bloqueado. Registre o aparelho de novo.");
        }

        var open = await db.CashSessions.AsNoTracking()
            .Where(s => s.RegisterId == register.Id && (s.Status == CashSessionStatus.Open || s.Status == CashSessionStatus.Counting))
            .OrderByDescending(s => s.OpenedAt).Select(s => new { s.Id, s.OperatorId, s.OpenedAt, s.DeviceEpoch }).FirstOrDefaultAsync(cancellationToken);
        var handshake = new PosHandshake(
            device.DeviceId, store.Id, store.Code, store.Name, register.Id, register.Number, register.DeviceEpoch, register.UiMode,
            PosSaleNumber.Prefix(store.Code, register.Number, register.DeviceEpoch), clock.GetUtcNow(),
            await db.CashSessions.AsNoTracking().Where(s => s.RegisterId == register.Id && s.Status == CashSessionStatus.Open && s.ReopenCount > 0)
                .Select(s => new PosReopenedCashSession(s.Id, s.OperatorId, s.OpenedAt, (long)(s.OpeningAmount * 100), s.ReopenCount)).FirstOrDefaultAsync(cancellationToken),
            open is null ? null : new PosOpenCashSession(open.Id, open.OperatorId, await users.DisplayNameAsync(open.OperatorId, cancellationToken) ?? "outro operador", open.OpenedAt, open.DeviceEpoch));
        return new PosHandshakeResult(handshake, rotation);
    }
}
