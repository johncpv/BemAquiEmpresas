using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Notices;

/// <summary>
/// Um aviso da conta na aba Avisos (MKT-00c2 CA 20): assunto (tópico neutro), id do recurso, quando chegou, situação e motivo. Sem corpo: não há corpo guardado.
/// <c>ResourceId</c> some depois do expurgo do conteúdo do evento (90 dias). <c>Stalled</c> diz que "Processar de novo" vale para ele.
/// </summary>
public sealed record ChannelNoticeItem(Guid Id, string Subject, string? ResourceId, DateTimeOffset ReceivedAt, string Status, string? Reason, bool Stalled);

public sealed record ChannelNoticesPageDto(IReadOnlyList<ChannelNoticeItem> Items, int Page, int PageSize, int Total);

/// <summary>
/// Leitura própria do módulo (MKT-00c2 CA 20): os avisos <b>daquela conta</b>, com <c>marketplaces.view</c>, e "Processar de novo" com <c>marketplaces.edit</c>
/// (conferidos no endpoint). A conta vem do id da URL no banco do tenant: de outra empresa ou inexistente, 404 (IDOR). As rotas de Configurações → Eventos
/// recebidos continuam exigindo <c>settings</c> e não mudam.
/// </summary>
public sealed class ChannelNoticeService(IMarketplacesDb db, ScopedWebhookEvents events)
{
    public const int MaxPageSize = 50;

    public async Task<Result<ChannelNoticesPageDto>> ListAsync(Guid accountId, PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (await ChannelOfAsync(accountId, cancellationToken) is not { } channel)
        {
            return NotFound();
        }

        var request = new PageRequest(Math.Max(1, page.Page), Math.Clamp(page.PageSize, 1, MaxPageSize));
        var rows = await events.ListAsync([channel], accountId, request, cancellationToken);
        var items = rows.Items.Select(r => new ChannelNoticeItem(
            r.Id, r.EventType, r.Payload is null ? null : ChannelNoticeHandler.Read(r.Payload)?.ResourceId, r.ReceivedAt, r.Status.ToString(), r.LastError,
            r.Status == WebhookEventStatus.DeadLettered)).ToList();
        return new ChannelNoticesPageDto(items, rows.Page, rows.PageSize, rows.Total);
    }

    public async Task<Result> ReprocessAsync(Guid accountId, Guid noticeId, CancellationToken cancellationToken = default)
    {
        if (await ChannelOfAsync(accountId, cancellationToken) is not { } channel)
        {
            return NotFound();
        }

        return await events.ReprocessAsync([channel], accountId, noticeId, cancellationToken);
    }

    private Task<string?> ChannelOfAsync(Guid accountId, CancellationToken cancellationToken) =>
        db.ChannelAccounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => (string?)a.Channel).FirstOrDefaultAsync(cancellationToken);

    private static Error NotFound() => Error.NotFound(Error.Codes.NotFound, "Conta do canal não encontrada.");
}
