using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.Configurator.Contracts;
using BemAqui.Engineering.Domain;
using BemAqui.Production.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Engineering.Application;

/// <summary>
/// Consumidor de <see cref="ConfigurationRevised"/> (CFG-04b CA 11): se a OS do item do projeto tem BOM <b>liberada</b> criada de uma revisão anterior do mesmo
/// memorial, quem tem <c>engineering.edit</c> recebe o aviso com o atalho para a aba BOM ("Revisar a BOM pelo memorial rev. N"). Só avisa: a BOM liberada nunca é
/// editada nem trocada aqui (muda por "Revisar", ENG-02). BOM em rascunho não gera aviso: a própria aba mostra "Há uma revisão mais nova do memorial".
/// Idempotente pela inbox e pela chave curta de aviso.
/// </summary>
public sealed class ConfigurationRevisedBomConsumer(
    IEngineeringDb db, IProductionOrders orders, IProductConfigurations configurations, IUserDirectory users, INotificationService notifications)
    : IIntegrationEventConsumer<ConfigurationRevised>
{
    public const string NotificationType = "bom-memorial-revised";

    public const string Permission = "engineering.edit";

    public async Task HandleAsync(ConfigurationRevised integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (integrationEvent.ProjectId is not { } projectId || integrationEvent.ProjectItemId is not { } projectItemId)
        {
            return;
        }

        var mine = (await orders.ByProjectAsync(projectId, cancellationToken))
            .Where(o => o.ProjectItemId == projectItemId && o.Type == ProductionOrderKind.Fabrication && o.Status != ProductionOrderState.Cancelled).ToList();
        if (mine.Count == 0)
        {
            return;
        }

        var ids = mine.Select(o => o.Id).ToList();
        var released = await db.Boms.AsNoTracking().Where(b => ids.Contains(b.ProductionOrderId) && b.Status == BomStatus.Released && b.CopiedFromConfigurationId != null)
            .Select(b => new { b.ProductionOrderId, ConfigurationId = b.CopiedFromConfigurationId!.Value }).ToListAsync(cancellationToken);
        if (released.Count == 0)
        {
            return;
        }

        var origins = await configurations.OriginsAsync(released.Select(b => b.ConfigurationId).Distinct().ToList(), cancellationToken);
        var recipients = (await users.UsersWithPermissionAsync(Permission, cancellationToken)).Order().ToList();
        foreach (var bom in released)
        {
            if (!origins.TryGetValue(bom.ConfigurationId, out var origin) || origin.Number != integrationEvent.Number || origin.Revision >= integrationEvent.Revision)
            {
                continue;
            }

            var order = mine.First(o => o.Id == bom.ProductionOrderId);
            var title = $"O memorial {integrationEvent.Number} foi revisado (rev. {integrationEvent.Revision}). A BOM liberada da {order.Number} segue na rev. {origin.Revision}: revise a BOM pelo memorial.";
            foreach (var user in recipients)
            {
                await notifications.NotifyOnceAsync(user, NotificationType, title, Link(order.Id), DedupKey(order.Id, integrationEvent.Revision), cancellationToken);
            }
        }
    }

    public static string Link(Guid orderId) => "/app/producao/os/" + orderId + "?aba=bom";

    public static string DedupKey(Guid orderId, int revision) => "cfgbom:" + orderId.ToString("N") + ":" + revision;
}
