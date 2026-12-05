using System.Globalization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.Configurator.Contracts;
using BemAqui.Configurator.Domain.Memorials;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Configurator.Application;

/// <summary>
/// Avisos do memorial de cálculo (CFG-03c), pelo mesmo <see cref="INotificationService"/> do resto do sistema: "Pedir validação" avisa quem tem
/// <c>configurator.approve</c> e a validação avisa de volta quem pediu. O texto leva só o número, o configurador (o produto) e o link: nunca cliente, valor,
/// custo nem a explicação. Uma falha ao avisar nunca desfaz o que o usuário acabou de gravar.
/// </summary>
public sealed class ConfigurationNotifier(
    IConfiguratorDb db, IUserDirectory users, INotificationService notifications, IQuoteItemOrigins origins, TimeProvider clock)
{
    public const string RequestedType = "configurator.validation_requested";
    public const string ValidatedType = "configurator.memorial_validated";

    /// <summary>Antirrepetição do aviso de pedido, por memorial (CFG-03c CA 1).</summary>
    public static readonly TimeSpan RequestWindow = TimeSpan.FromHours(1);

    public const string ApprovePermission = "configurator.approve";

    public static string MemorialLink(Guid id) => "/app/configurador/memoriais/" + id.ToString("D");

    /// <summary>
    /// Avisa quem valida. <paramref name="previousRequestedAt"/> é o pedido anterior (antes de gravar o novo): dentro de 1 hora, não avisa de novo. A chave de
    /// deduplicação é curta (id e hora cheia) porque o serviço de notificação recusa chave com mais de 200 caracteres.
    /// </summary>
    public async Task ValidationRequestedAsync(Configuration memorial, DateTimeOffset? previousRequestedAt, Guid? requester, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(memorial);
        var now = clock.GetUtcNow();
        if (previousRequestedAt is { } previous && now - previous < RequestWindow)
        {
            return;
        }

        var name = await db.Configurators.IgnoreQueryFilters().AsNoTracking().Where(c => c.Id == memorial.ConfiguratorId).Select(c => c.Name).FirstOrDefaultAsync(cancellationToken);
        var title = $"Memorial {memorial.Number}{(string.IsNullOrWhiteSpace(name) ? string.Empty : $" ({name})")} espera a sua validação.";
        var bucket = (now.ToUnixTimeSeconds() / 3600).ToString(CultureInfo.InvariantCulture);
        var key = $"cfg-req:{memorial.Id:N}:{bucket}";
        foreach (var user in await users.UsersWithPermissionAsync(ApprovePermission, cancellationToken))
        {
            if (user == requester)
            {
                continue; // quem pediu não precisa ser avisado do próprio pedido
            }

            await notifications.NotifyOnceAsync(user, RequestedType, title, MemorialLink(memorial.Id), key, cancellationToken);
        }
    }

    /// <summary>Avisa quem pediu a validação (quando o memorial a teve pedida e quem validou é outra pessoa).</summary>
    public async Task ValidatedAsync(Configuration memorial, Guid? requestedBy, Guid? validator, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(memorial);
        if (requestedBy is not { } to || to == validator)
        {
            return;
        }

        var withAdjustments = memorial.AdjustmentCount > 0;
        var title = withAdjustments
            ? $"Memorial {memorial.Number} validado com ajustes: atualize o item."
            : $"Memorial {memorial.Number} validado.";
        var link = MemorialLink(memorial.Id);
        if (memorial.QuoteItemId is { } item && await origins.QuoteIdAsync(item, cancellationToken) is { } quote)
        {
            link = "/app/orcamentos/" + quote.ToString("D");
        }

        await notifications.NotifyOnceAsync(to, ValidatedType, title, link, $"cfg-val:{memorial.Id:N}", cancellationToken);
    }
}
