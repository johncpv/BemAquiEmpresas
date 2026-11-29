using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.BuildingBlocks.WhatsApp;

/// <summary>Mensagem recente na tela (telefone mascarado, só os 4 últimos dígitos).</summary>
public sealed record WhatsAppRecentMessage(Guid Id, string To, string Template, string Status, string? Error, DateTimeOffset CreatedAt);

/// <summary>
/// Configurações → Integrações → WhatsApp (CA 6). <c>Connection</c>: <c>none</c>, <c>active</c> ou <c>suspended</c>. <c>NextStep</c>: o que falta, em
/// linguagem simples ("Conecte o Conecta", "Autorize de novo para o Conecta mandar WhatsApp"); nulo quando nada falta do lado do ERP.
/// </summary>
public sealed record WhatsAppSettingsView(
    bool Enabled, string Connection, bool ScopeMissing, bool Ready, string? NextStep, int SentToday, int DailyCap, int RecipientCap, IReadOnlyList<WhatsAppRecentMessage> Recent);

public sealed record WhatsAppSettingsInput(bool Enabled);

public sealed class WhatsAppSettingsService(BemAquiDbContext db, WhatsAppDispatcher dispatcher, IOptions<WhatsAppOptions> options, TimeProvider clock)
{
    public const string ConnectStep = "Conecte o Conecta";
    public const string ReauthorizeStep = "Autorize de novo para o Conecta mandar WhatsApp";
    public const string NotReadyMessage = "Para ligar, o Conecta precisa estar conectado e autorizado a mandar WhatsApp.";

    public async Task<WhatsAppSettingsView> GetAsync(CancellationToken cancellationToken = default)
    {
        var channel = await dispatcher.ChannelAsync(cancellationToken);
        var connection = channel.Connection is null ? "none" : channel.Connection.Active ? "active" : "suspended";
        var missing = channel.ScopeMissing || channel.EventMissing;
        var ready = connection == "active" && !missing;
        var next = connection == "none" ? ConnectStep : !ready ? ReauthorizeStep : null;
        var dayStart = WhatsAppRules.DayStart(clock.GetUtcNow());
        var sentToday = channel.Connection is { } c
            ? await db.WhatsAppLogs.AsNoTracking().CountAsync(l => l.ConnectionId == c.ConnectionId && l.ReleasedAt >= dayStart, cancellationToken)
            : 0;
        var recent = (await db.WhatsAppLogs.AsNoTracking().OrderByDescending(l => l.CreatedAt).Take(10)
                .Select(l => new { l.Id, l.To, l.Template, l.Status, l.Error, l.CreatedAt }).ToListAsync(cancellationToken))
            .Select(l => new WhatsAppRecentMessage(l.Id, IntegrationData.MaskPhone(l.To), l.Template, l.Status.ToString(), l.Error, l.CreatedAt)).ToList();
        return new WhatsAppSettingsView(channel.Enabled, connection, missing, ready, next, sentToday, options.Value.PerConnection, options.Value.PerRecipient, recent);
    }

    /// <summary>Liga ou desliga (<c>settings.edit</c> + 2FA de novo, na rota). Ligar exige o Conecta pronto; desligar vale sempre. Auditado.</summary>
    public async Task<Result<WhatsAppSettingsView>> SetAsync(WhatsAppSettingsInput input, Guid userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Enabled)
        {
            var channel = await dispatcher.ChannelAsync(cancellationToken);
            if (channel.Connection is not { Active: true } || channel.ScopeMissing || channel.EventMissing)
            {
                return Error.Validation("whatsapp_not_ready", NotReadyMessage);
            }
        }

        var row = await db.WhatsAppSettingsRows.FirstOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            row = new WhatsAppSettings();
            db.WhatsAppSettingsRows.Add(row);
        }

        row.Enabled = input.Enabled;
        row.UpdatedAt = clock.GetUtcNow();
        row.UpdatedBy = userId;
        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(cancellationToken);
    }
}
