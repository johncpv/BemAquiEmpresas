using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Payouts;

/// <summary>
/// Executor do pedido <c>payouts.import</c> (MKT-00m1 CA 4; MKT-01h CA 7 e 9): lê no canal, com a credencial da conta, o relatório do dia da chave e entrega ao
/// <see cref="ChannelPayoutImporter"/>. O canal que gera o relatório sob pedido responde em passos (pedir, consultar, baixar): enquanto o relatório está sendo
/// gerado, o executor <b>não espera</b> — põe o próximo passo na fila, com a marca do passo e a espera, e termina (o worker fica livre); passou do número de voltas da
/// configuração, desiste do dia com aviso na Saúde (a pessoa envia o arquivo). Conta sem conferência pronta (sem "Onde o dinheiro cai" ou sem o Financeiro) não chama
/// o canal. Falha de credencial e "muitas chamadas" ficam com a fila; o canal que não alcança o relatório (recusa) não falha o job; o relatório recusado vai para a
/// Saúde da integração, sem nada gravado. O custo declarado é o do passo mais caro do conector; o que não foi usado volta ao orçamento.
/// </summary>
public sealed class ImportPayoutsExecutor(
    IMarketplacesDb db,
    ChannelPayoutImporter importer,
    IChannelHealth health,
    PayoutAttachmentPurger purger,
    IServiceProvider services,
    TimeProvider clock,
    IOptions<PayoutOptions> options) : ISyncExecutor
{
    public const string HealthKind = "payout_rejected";

    /// <summary>Aviso da Saúde enquanto o canal gera o relatório (CA 20: "O relatório ainda está sendo gerado pelo canal"); fecha quando o relatório chega.</summary>
    public const string GeneratingKind = "payout_generating";

    public const string NotQueuedMessage = "a próxima leitura do relatório não pôde ser agendada. Use \"Ler os repasses agora\" mais tarde.";

    public const string GeneratingMessage = "O relatório ainda está sendo gerado pelo canal.";

    public const string GaveUpMessage = "O canal não terminou de gerar o relatório de repasses a tempo. Envie o relatório do canal pela tela de Repasses.";

    /// <summary>Marca do passo devolvida pelo conector (só identificador) e quantas voltas já foram dadas.</summary>
    public const string PendingKey = "report";

    public const string PollsKey = "polls";

    public string Kind => PayoutSyncKinds.Import;

    public SyncPriority Priority => SyncPriority.Import;

    public IReadOnlyCollection<string> PayloadKeys => [PendingKey, PollsKey];

    public int CallCost(IMarketplaceConnector connector) => Math.Max(1, connector?.PayoutReportCalls ?? 1);

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (PayoutSyncKinds.Day(context.Key) is not { } day || !context.Connector.Capabilities.HasFlag(ConnectorCapabilities.PayoutReport))
        {
            return SyncExecution.NoCall;
        }

        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == context.Call.Account.AccountId, cancellationToken);
        if (account is null || importer.Readiness(account) is not null)
        {
            return SyncExecution.NoCall;
        }

        // A marca e a contagem vêm da fila (gravadas por este executor), mas são conferidas de novo: fora da forma, recomeça do primeiro passo.
        var pending = context.Payload.GetValueOrDefault(PendingKey) is { } mark && SyncKinds.IsKey(mark) ? mark : null;
        var polls = int.TryParse(context.Payload.GetValueOrDefault(PollsKey), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var p)
            ? Math.Clamp(p, 0, 1000) : 0;
        var result = await context.Connector.GetPayoutReportStepAsync(context.Call, day, day, pending, cancellationToken);
        if (result is null || (result.IsSuccess && result.Value is null))
        {
            return SyncExecution.Ok;
        }

        if (!result.IsSuccess)
        {
            var error = ConnectorGuard.CheckError(result.Error);
            if (error is ConnectorError.RejectedError or ConnectorError.NotFoundError)
            {
                // CA 9: o acesso não alcança o relatório (ou a conta não tem permissão): o job não falha; a tela oferece "Enviar o relatório do canal".
                await health.ResolveAsync(account.Id, GeneratingKind, context.Key, cancellationToken);
                return SyncExecution.Ok;
            }

            return SyncExecution.Fail(error);
        }

        var step = result.Value!;
        if (step.Report is not { } raw)
        {
            if (step.Pending is not { } next || !SyncKinds.IsKey(next))
            {
                return SyncExecution.Ok;
            }

            if (polls + 1 > Math.Max(1, options.Value.ReportMaxPolls))
            {
                await health.ResolveAsync(account.Id, GeneratingKind, context.Key, cancellationToken);
                await health.RecordAsync(account.Id, HealthKind, context.Key, HealthSeverity.Warning, "Repasse de " + context.Key + ": " + GaveUpMessage, cancellationToken);
                return SyncExecution.Ok;
            }

            await health.RecordAsync(account.Id, GeneratingKind, context.Key, HealthSeverity.Info, GeneratingMessage, cancellationToken);
            var wait = TimeSpan.FromMinutes(Math.Max(1, options.Value.ReportPollMinutes));
            if (step.RetryAfter is { } asked && asked > wait)
            {
                wait = asked < ConnectorGuard.MaxRetryAfter ? asked : ConnectorGuard.MaxRetryAfter;
            }

            // Resolvido na hora do uso (a fila depende dos executores: injetar a fila aqui faria um ciclo).
            var queue = services.GetRequiredService<ISyncQueue>();
            var payload = new Dictionary<string, string> { [PendingKey] = next, [PollsKey] = (polls + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) };
            var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, Kind, context.Key, SyncRequestOrigin.System, payload, NotBefore: clock.GetUtcNow().Add(wait)),
                cancellationToken);
            // Revisão B4: juntado a um pedido igual já na fila, quem segue é ele (com a própria contagem) e o aviso fica aberto até ele decidir; sem lugar na fila
            // (cheia ou módulo desligado), a leitura para aqui: o aviso de "gerando" fecha e fica o aviso de que a leitura não continuou.
            if (!queued.IsSuccess || queued.Value is not (SyncEnqueueOutcome.Created or SyncEnqueueOutcome.Merged))
            {
                await health.ResolveAsync(account.Id, GeneratingKind, context.Key, cancellationToken);
                await health.RecordAsync(account.Id, HealthKind, context.Key, HealthSeverity.Warning, "Repasse de " + context.Key + ": " + NotQueuedMessage, cancellationToken);
            }

            return SyncExecution.Ok;
        }

        await health.ResolveAsync(account.Id, GeneratingKind, context.Key, cancellationToken);
        var imported = await importer.ImportAsync(account, raw, PayoutSource.Api, null, null, null, cancellationToken);
        if (imported.IsSuccess)
        {
            // A leitura da API que trocou as linhas de um repasse de arquivo deixa o arquivo anterior para eliminar (revisão B4).
            await purger.RemoveStaleAsync(imported.Value.ImportId, cancellationToken);
        }

        if (!imported.IsSuccess && imported.Error!.Code is not ("payout_empty" or ChannelPayoutImporter.AlreadyImportedCode))
        {
            await health.RecordAsync(account.Id, HealthKind, context.Key, HealthSeverity.Warning, "Repasse de " + context.Key + " recusado: " + imported.Error.Message, cancellationToken);
        }

        return SyncExecution.Ok;
    }
}
