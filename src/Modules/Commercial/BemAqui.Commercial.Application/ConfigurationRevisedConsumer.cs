using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.Configurator.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Consumidor de <see cref="ConfigurationRevised"/> (CFG-04b CA 7): quando a revisão validada muda o que foi vendido, avisa o gerente do projeto com o atalho para
/// o Projeto 360. Só avisa: não cria nem aprova aditivo, não mexe no contrato, no snapshot, nos marcos nem nos títulos. A faixa "Aditivo pendente" do projeto é
/// calculada na leitura (<see cref="ProjectSpecificationService"/>), sem estado gravado aqui. Idempotente pela inbox e pela chave curta de aviso.
/// </summary>
public sealed class ConfigurationRevisedConsumer(ICommercialDb db, INotificationService notifications) : IIntegrationEventConsumer<ConfigurationRevised>
{
    public const string NotificationType = "memorial-changed-sold";

    public async Task HandleAsync(ConfigurationRevised integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (!integrationEvent.CommercialChanged || integrationEvent.ProjectId is not { } projectId)
        {
            return;
        }

        var project = await db.Projects.AsNoTracking().Where(p => p.Id == projectId).Select(p => new { p.Id, p.Number, p.ManagerUserId }).FirstOrDefaultAsync(cancellationToken);
        if (project?.ManagerUserId is not { } manager)
        {
            return;
        }

        var title = $"O memorial {integrationEvent.Number} rev. {integrationEvent.Revision} mudou o que foi vendido no projeto {project.Number}. Veja se precisa de aditivo.";
        // Chave curta (a de mais de 200 caracteres falha em silêncio): o id do memorial em 32 caracteres e o prefixo.
        await notifications.NotifyOnceAsync(manager, NotificationType, title, Link(project.Id), DedupKey(integrationEvent.ConfigurationId), cancellationToken);
    }

    public static string Link(Guid projectId) => "/app/projetos/" + projectId;

    public static string DedupKey(Guid configurationId) => "cfgrev:" + configurationId.ToString("N");
}
