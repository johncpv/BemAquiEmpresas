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
/// "Enviar o arquivo do canal" (MKT-00m1 CA 4, 5 e 7, S-10): o arquivo enviado por pessoa é entrada não confiável. Antes de qualquer leitura: conta do tenant (senão
/// 404), conferência pronta (CA 3), teto de tamanho e a triagem do anexo (lista de tipos pelo conteúdo e antivírus). Depois o conector do canal lê (função pura) e
/// o núcleo saneia: relatório de outra conta, ilegível ou de layout desconhecido é recusado e <b>nada é gravado</b>; a mensagem diz o motivo sem repetir o conteúdo.
/// O repasse aceito leva o selo "arquivo enviado por {pessoa}" e o anexo (dado do comprador) com o prazo de eliminação contado da importação (S-7).
/// </summary>
public sealed class ChannelPayoutUploads(
    IMarketplacesDb db,
    ChannelPayoutImporter importer,
    PayoutFileReader files,
    AttachmentService attachments,
    ICurrentUser currentUser,
    ConnectorResolver connectors,
    PayoutAttachmentPurger purger,
    IOptions<PayoutOptions> options)
{
    /// <summary>Dono do anexo do relatório bruto: leitura com <c>marketplaces.view_buyer_data</c> e auditada; só entra pela importação.</summary>
    public const string AttachmentOwner = "ChannelPayoutImport";

    public const string PurgedMarker = "Relatório do canal eliminado pelo prazo de guarda";

    public const string UnreadableMessage = "O relatório do canal não pôde ser lido: confira se é o relatório de liberações.";

    public async Task<Result<PayoutImportResult>> UploadAsync(Guid accountId, string fileName, byte[] content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Conta do canal não encontrada.");
        }

        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (importer.Readiness(account) is { } notReady)
        {
            return notReady;
        }

        if (content.Length == 0 || content.Length > options.Value.MaxFileBytes)
        {
            var message = $"O arquivo precisa ter até {options.Value.MaxFileBytes / 1024 / 1024} MB e não pode estar vazio.";
            return Error.Validation("payout_file_size", message, new Dictionary<string, string[]> { ["file"] = [message] });
        }

        var screened = await attachments.ScreenAsync(AttachmentOwner, fileName, content, cancellationToken);
        if (!screened.IsSuccess)
        {
            return screened.Error!;
        }

        if (files.Read(account.Channel, content) is not { } raw)
        {
            return Error.Validation("payout_unreadable", UnreadableMessage, new Dictionary<string, string[]> { ["file"] = [UnreadableMessage] });
        }

        // Revisão M1: o arquivo novo é gravado no storage dentro da importação; se ela não chega ao commit, o conteúdo recém-gravado sai (não sobra dado do comprador
        // órfão). O anexo substituído só sai do storage depois do commit (fica em StaleAttachmentIds até lá; a eliminação diária também o tira).
        var file = screened.Value;
        Attachment? stored = null;
        Result<PayoutImportResult> result;
        try
        {
            result = await importer.ImportAsync(account, raw, PayoutSource.File, currentUser.UserId, file.Sha256, async import =>
            {
                stored = await attachments.StoreScreenedAsync(AttachmentOwner, import.Id, file, cancellationToken);
                return stored.Id;
            }, cancellationToken);
        }
        catch
        {
            if (stored is not null)
            {
                await attachments.DiscardUncommittedAsync(stored, CancellationToken.None);
            }

            throw;
        }

        if (!result.IsSuccess)
        {
            if (stored is not null)
            {
                await attachments.DiscardUncommittedAsync(stored, CancellationToken.None);
            }

            return result;
        }

        await purger.RemoveStaleAsync(result.Value.ImportId, cancellationToken);
        return result;
    }
}

/// <summary>
/// Executor do pedido <c>payouts.import</c> (MKT-00m1 CA 4): lê no canal, com a credencial da conta, o relatório do dia da chave e entrega ao
/// <see cref="ChannelPayoutImporter"/>. Conta sem conferência pronta (sem "Onde o dinheiro cai" ou sem o Financeiro) não chama o canal. Falha de credencial e
/// "muitas chamadas" ficam com a fila; o relatório recusado vai para a Saúde da integração, sem nada gravado.
/// </summary>
public sealed class ImportPayoutsExecutor(IMarketplacesDb db, ChannelPayoutImporter importer, IChannelHealth health, PayoutAttachmentPurger purger) : ISyncExecutor
{
    public const string HealthKind = "payout_rejected";

    public string Kind => PayoutSyncKinds.Import;

    public SyncPriority Priority => SyncPriority.Import;

    public IReadOnlyCollection<string> PayloadKeys => [];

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

        var result = await context.Connector.GetPayoutReportAsync(context.Call, day, day, cancellationToken);
        if (result is null || (result.IsSuccess && result.Value is null))
        {
            return SyncExecution.Ok;
        }

        if (!result.IsSuccess)
        {
            var error = ConnectorGuard.CheckError(result.Error);
            return error is ConnectorError.RejectedError or ConnectorError.NotFoundError ? SyncExecution.Ok : SyncExecution.Fail(error);
        }

        var imported = await importer.ImportAsync(account, result.Value!, PayoutSource.Api, null, null, null, cancellationToken);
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

public sealed record PayoutImportArgs;

/// <summary>
/// Job diário por tenant (MKT-00m1 CA 4): para cada conta conectada, com o canal liberado, o canal que lê o relatório pela API e a conferência pronta, enfileira
/// <c>payouts.import</c> do dia anterior (junta com o que já estiver na fila). Só enfileira; quem chama o canal é a fila, no lote e no tempo dela (S-9). Confere os
/// módulos: sem <c>marketplaces</c> ou sem <c>finance</c>, nada.
/// </summary>
public sealed class PayoutImportJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<PayoutImportJob> logger)
    : TenantJob<PayoutImportArgs>(directory, scopes, logger)
{
    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, PayoutImportArgs args, CancellationToken cancellationToken)
    {
        var resolved = services.GetRequiredService<TenantContextHolder>().Resolved;
        if (resolved?.IsReleased(ConnectorResolver.BaseModule) != true || !resolved.IsReleased(ChannelPayoutImporter.FinanceModule))
        {
            return;
        }

        var db = services.GetRequiredService<IMarketplacesDb>();
        var resolver = services.GetRequiredService<ConnectorResolver>();
        var reader = services.GetRequiredService<PayoutFileReader>();
        var queue = services.GetRequiredService<ISyncQueue>();
        var yesterday = BusinessTime.Today(services.GetRequiredService<TimeProvider>()).AddDays(-1);
        var accounts = await db.ChannelAccounts.AsNoTracking().Where(a => a.Status == ChannelAccountStatus.Connected && a.ReceivingAccountId != null)
            .Select(a => new { a.Id, a.Channel }).ToListAsync(cancellationToken);
        foreach (var account in accounts.Where(a => resolver.IsChannelReleased(a.Channel) && reader.ReadsByApi(a.Channel)))
        {
            await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, PayoutSyncKinds.Import, PayoutSyncKinds.Key(yesterday), SyncRequestOrigin.System), cancellationToken);
        }
    }
}

/// <summary>Recorrente global diário da importação de repasses: um job por tenant ativo com <c>marketplaces</c> liberado, com o id do tenant.</summary>
public sealed class PayoutImportRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs, ITenantResolver resolver)
    : GlobalRecurringJob<PayoutImportJob, PayoutImportArgs>(directory, jobs)
{
    public const string Id = "marketplaces-payout-import";
    public const string Cron = "20 6 * * *";

    protected override string Queue => JobQueues.Channels;

    protected override PayoutImportArgs ArgsFor(TenantInfo tenant) => new();

    protected override async Task<bool> ShouldEnqueueAsync(TenantInfo tenant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        var resolved = await resolver.FindByIdAsync(tenant.Id, cancellationToken);
        return resolved?.IsReleased(ConnectorResolver.BaseModule) == true && resolved.IsReleased(ChannelPayoutImporter.FinanceModule);
    }
}

/// <summary>
/// Eliminação do relatório bruto (MKT-00m1 CA 17, S-7): o anexo (com dado do comprador) sai no dia contado da importação, confirmado ou não; as liberações (sem dado
/// pessoal) ficam. Roda na rotina diária de eliminação do dado do comprador, que roda <b>mesmo com o módulo desligado</b> e com a empresa suspensa.
/// </summary>
public sealed partial class PayoutAttachmentPurger(IMarketplacesDb db, AttachmentService attachments, TimeProvider clock, ILogger<PayoutAttachmentPurger> logger)
{
    public const int BatchSize = 200;

    public const string ReplacedMarker = "Relatório do canal substituído";

    /// <summary>
    /// Tira do storage os anexos substituídos do repasse (relatório corrigido ou trocado pela leitura da API), depois do commit da importação (revisão M1). Falha aqui
    /// não desfaz a importação: o anexo continua em <see cref="PayoutImport.StaleAttachmentIds"/> e a eliminação diária tenta de novo.
    /// </summary>
    public async Task RemoveStaleAsync(Guid importId, CancellationToken cancellationToken = default)
    {
        try
        {
            var import = await db.PayoutImports.FirstOrDefaultAsync(i => i.Id == importId, cancellationToken);
            if (import is null || import.StaleAttachmentIds.Count == 0)
            {
                return;
            }

            await RemoveStaleAsync(import, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogStaleKept(logger, ex, importId);
        }
    }

    private async Task RemoveStaleAsync(PayoutImport import, CancellationToken cancellationToken)
    {
        var removed = new List<Guid>();
        foreach (var id in import.StaleAttachmentIds)
        {
            await attachments.RemoveContentAsync(ChannelPayoutUploads.AttachmentOwner, import.Id, id, ReplacedMarker, cancellationToken);
            removed.Add(id);
        }

        import.StaleAttachmentsRemoved(removed);
    }

    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        var stale = await db.PayoutImports.Where(i => i.StaleAttachmentIds.Count > 0).OrderBy(i => i.Id).Take(BatchSize).ToListAsync(cancellationToken);
        foreach (var import in stale)
        {
            await RemoveStaleAsync(import, cancellationToken);
        }

        if (stale.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        var today = BusinessTime.Today(clock);
        var due = await db.PayoutImports.Where(i => i.FileAttachmentId != null && i.AttachmentPurgedAt == null && i.AttachmentPurgeAfter != null && i.AttachmentPurgeAfter <= today)
            .OrderBy(i => i.AttachmentPurgeAfter).ThenBy(i => i.Id).Take(BatchSize).ToListAsync(cancellationToken);
        var now = clock.GetUtcNow();
        foreach (var import in due)
        {
            await attachments.RemoveContentAsync(ChannelPayoutUploads.AttachmentOwner, import.Id, import.FileAttachmentId!.Value, ChannelPayoutUploads.PurgedMarker, cancellationToken);
            import.MarkAttachmentPurged(now);
        }

        if (due.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return due.Count + stale.Count;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Anexo substituído do repasse {ImportId} fica para a eliminação diária")]
    private static partial void LogStaleKept(ILogger logger, Exception exception, Guid importId);
}
